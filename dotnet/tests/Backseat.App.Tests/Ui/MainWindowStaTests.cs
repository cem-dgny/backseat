using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Backseat.App.Controls.Character;
using Backseat.App.Controls.Common;
using Backseat.App.Controls.Live;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Tests.Services;
using Backseat.App.Themes;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.App.Views.Diagnostics;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.State;
using Backseat.Windows.Input;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class MainWindowStaTests
{
    [Fact]
    public void MainWindow_renders_all_views_and_live_states_at_wide_and_compact_with_no_binding_errors()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new WindowHarness();
            ShellViewModel shell = harness.Shell;
            var window = new MainWindow(shell);
            try
            {
                TestWindowPlacement.PositionOnSecondaryMonitor(window);
                window.Show();

                foreach ((string viewName, AppView view, Type viewType) in Views())
                {
                    shell.NavigateCommand.Execute(viewName);
                    if (view == AppView.Settings)
                    {
                        WaitForCompleted(shell.Settings.EnsureLoadedAsync());
                    }

                    IReadOnlyList<UiSnapshot> snapshots = view == AppView.Live
                        ? harness.LiveStates()
                        : [harness.ReadySnapshot()];

                    foreach (UiSnapshot snapshot in snapshots)
                    {
                        shell.ApplySnapshot(snapshot);
                        foreach ((int width, int height, AdaptiveState expected, double sidebarWidth, bool companionVisible, double companionWidth) in new[]
                                 {
                                     (VisualFixture.WideWidth, VisualFixture.WideHeight, AdaptiveState.Wide, 224.0, true, 320.0),
                                     (960, 800, AdaptiveState.Medium, 200.0, true, 320.0),
                                     (760, 800, AdaptiveState.Narrow, 64.0, true, 260.0),
                                     (VisualFixture.CompactWidth, VisualFixture.CompactHeight, AdaptiveState.Compact, 56.0, false, 260.0),
                                 })
                        {
                            if (view == AppView.Live)
                            {
                                shell.CompanionOpen = companionVisible;
                            }

                            byte[] png = VisualFixture.RenderPng(window, width, height);

                            Assert.True(png.Length > 8);
                            Assert.Equal(expected, shell.Adaptive);
                            Assert.Equal(shell.Adaptive, shell.Live.Adaptive);
                            Assert.Equal(view, shell.ActiveView);
                            Assert.Same(shell, window.DataContext);

                            Border sidebar = FindNamed<Border>(window, "SidebarBorder");
                            Border bottomDock = FindNamed<Border>(window, "BottomDockHost");
                            FrameworkElement sidebarDock = FindNamed<FrameworkElement>(window, "SidebarStatusDock");
                            Assert.Equal(shell.SidebarWidth, sidebar.ActualWidth, 1.0);
                            Assert.Equal(sidebarWidth, shell.SidebarWidth);
                            Assert.Equal(sidebarWidth, sidebar.ActualWidth, 1.0);
                            Assert.Equal(
                                expected is AdaptiveState.Wide or AdaptiveState.Medium ? Visibility.Visible : Visibility.Collapsed,
                                sidebarDock.Visibility);
                            Assert.Equal(
                                expected is AdaptiveState.Wide or AdaptiveState.Medium ? Visibility.Collapsed : Visibility.Visible,
                                bottomDock.Visibility);

                            Assert.True(window.ActualWidth <= width + 1.0, $"Window overflowed at {width}: {window.ActualWidth}");
                            Assert.True(
                                sidebar.ActualWidth + 1.0 <= window.ActualWidth + 1.0,
                                $"Sidebar overflowed at {width}: {sidebar.ActualWidth}");

                            var host = FindNamed<ContentControl>(window, "ViewHost");
                            Assert.NotNull(host.Content);
                            Assert.IsType(viewType, host.Content);
                            Assert.True(
                                host.ActualWidth <= width + 1.0,
                                $"View host overflowed at {width}: {host.ActualWidth}");
                            Assert.True(
                                host.ActualWidth >= 0 && host.ActualHeight > 0,
                                $"View host collapsed at {width}.");
                            Assert.InRange(
                                shell.Live.CompanionWidth,
                                UiWindowState.CompanionWidthMin,
                                UiWindowState.CompanionWidthMax);
                            if (view == AppView.Live)
                            {
                                Assert.Equal(companionWidth, shell.Live.CompanionWidth);
                                Border companionHost = FindVisualChildren<Border>((DependencyObject)host.Content)
                                    .First(border => border.Name == "CompanionHost");
                                Border drawerHost = FindVisualChildren<Border>((DependencyObject)host.Content)
                                    .First(border => border.Name == "CompanionDrawerHost");
                                bool inlineLayout = expected is AdaptiveState.Wide or AdaptiveState.Medium;
                                Assert.Equal(
                                    inlineLayout && companionVisible ? Visibility.Visible : Visibility.Collapsed,
                                    companionHost.Visibility);
                                Assert.Equal(
                                    !inlineLayout && companionVisible ? Visibility.Visible : Visibility.Collapsed,
                                    drawerHost.Visibility);
                                if (companionVisible && inlineLayout)
                                {
                                    Assert.Equal(companionWidth, companionHost.ActualWidth, 1.0);
                                }
                                else if (companionVisible)
                                {
                                    Assert.Equal(shell.Live.CompanionDrawerWidth, drawerHost.ActualWidth, 1.0);
                                }
                            }
                            else if (view == AppView.Character)
                            {
                                HistoryDrawerControl drawer = FindVisualChildren<HistoryDrawerControl>(
                                    (DependencyObject)host.Content).Single();
                                Assert.Equal(width < 880, drawer.IsCompact);
                            }

                            var sidebarStatus = FindNamed<StatusDockControl>(window, "SidebarStatusDock");
                            var bottomStatus = FindNamed<StatusDockControl>(window, "BottomStatusDock");
                            Assert.Equal(shell.Live.StatusHeadline, sidebarStatus.EffectiveLabel);
                            Assert.Equal(shell.Live.StatusDetail, sidebarStatus.Detail);
                            Assert.Equal(shell.Live.StatusHeadline, bottomStatus.EffectiveLabel);
                            Assert.Equal(shell.Live.StatusDetail, bottomStatus.Detail);

                            if (expected is AdaptiveState.Narrow or AdaptiveState.Compact)
                            {
                                Assert.True(bottomDock.ActualHeight > 0, "Bottom status dock has no height.");
                                Assert.True(
                                    bottomDock.ActualWidth <= width + 1.0,
                                    $"Bottom dock overflowed at {width}: {bottomDock.ActualWidth}");
                            }
                        }
                    }
                }

                Assert.NotNull(window.FindName("NavLive"));
                Assert.Equal("NavLive", AutomationProperties.GetAutomationId((DependencyObject)window.FindName("NavLive")));
                Assert.Null(window.FindName("NavCharacter"));
                Assert.Null(window.FindName("NavGuides"));
                Assert.Equal("NavSettings", AutomationProperties.GetAutomationId((DependencyObject)window.FindName("NavSettings")));
                Assert.Equal("ViewHost", AutomationProperties.GetAutomationId((DependencyObject)window.FindName("ViewHost")));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData(VisualFixture.WideWidth, VisualFixture.WideHeight, ThemeCatalog.CarbonCobalt)]
    [InlineData(VisualFixture.WideWidth, VisualFixture.WideHeight, ThemeCatalog.ObsidianAzure)]
    [InlineData(VisualFixture.CompactWidth, VisualFixture.CompactHeight, ThemeCatalog.CarbonCobalt)]
    [InlineData(VisualFixture.CompactWidth, VisualFixture.CompactHeight, ThemeCatalog.ObsidianAzure)]
    public void MainSidebar_removes_wordmark_keeps_profile_nav_top_padding_and_both_dark_themes(
        int width,
        int height,
        string themeKey)
    {
        RunWithBindingTrace(() =>
        {
            ResourceDictionary resources = Application.Current!.Resources;
            ThemePaletteService.ApplyTheme(themeKey, resources);
            try
            {
                using var harness = new WindowHarness();
                ShellViewModel shell = harness.Shell;
                var window = new MainWindow(shell);
                try
                {
                    Assert.Equal("Backseat", window.Title);
                    Assert.NotNull(window.Icon);

                    byte[] png = VisualFixture.RenderPng(window, width, height);
                    Assert.True(png.Length > 8);
                    Assert.Equal(themeKey, ThemePaletteService.CurrentThemeKey);

                    Border sidebar = FindNamed<Border>(window, "SidebarBorder");
                    var sidebarBackground = Assert.IsType<SolidColorBrush>(sidebar.Background);
                    Assert.Equal(
                        ThemePaletteService.GetPaletteColors(themeKey)["BgSidebar"],
                        sidebarBackground.Color);
                    Assert.Null(window.FindName("BrandText"));
                    Assert.DoesNotContain(
                        FindVisualChildren<TextBlock>(sidebar),
                        text => text.Visibility == Visibility.Visible
                            && string.Equals(text.Text, "Backseat", StringComparison.Ordinal));
                    Assert.Empty(FindVisualChildren<Image>(sidebar));

                    Button profile = FindNamed<Button>(window, "ProfileButton");
                    Button navLive = FindNamed<Button>(window, "NavLive");
                    StatusDockControl sidebarDock = FindNamed<StatusDockControl>(window, "SidebarStatusDock");

                    Rect profileBounds = profile.TransformToAncestor(sidebar)
                        .TransformBounds(new Rect(0, 0, profile.ActualWidth, profile.ActualHeight));
                    Rect navBounds = navLive.TransformToAncestor(sidebar)
                        .TransformBounds(new Rect(0, 0, navLive.ActualWidth, navLive.ActualHeight));

                    Assert.True(profile.ActualHeight >= 44.0 - 1.0);
                    Assert.Equal(12.0, profileBounds.Top, 1.0);
                    Assert.Equal(profileBounds.Bottom + 8.0, navBounds.Top, 1.0);
                    Assert.Equal(shell.IsDockInSidebar ? Visibility.Visible : Visibility.Collapsed, sidebarDock.Visibility);

                    string? outputDir = Environment.GetEnvironmentVariable("BACKSEAT_QA_PNG_DIR");
                    if (!string.IsNullOrWhiteSpace(outputDir))
                    {
                        Directory.CreateDirectory(outputDir);
                        File.WriteAllBytes(
                            Path.Combine(outputDir, $"sidebar_profile_first_{themeKey}_{width}x{height}.png"),
                            png);
                    }
                }
                finally
                {
                    window.Close();
                }
            }
            finally
            {
                ThemePaletteService.ApplyTheme(ThemeCatalog.CarbonCobalt, resources);
            }
        });
    }

    [Fact]
    public void Status_dock_shows_live_headline_detail_thinking_stop_without_duplicate_new_chat()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new WindowHarness();
            ShellViewModel shell = harness.Shell;
            var window = new MainWindow(shell);
            try
            {
                TestWindowPlacement.PositionOnSecondaryMonitor(window);
                window.Show();
                window.UpdateLayout();

                StatusDockControl dock = FindNamed<StatusDockControl>(window, "SidebarStatusDock");
                Button stop = FindVisualChildren<Button>(dock)
                    .Single(button => AutomationProperties.GetName(button) == "Stop speaking");
                Assert.Contains(
                    FindVisualChildren<Button>(dock),
                    button => AutomationProperties.GetName(button) == "Mute voice");
                Assert.DoesNotContain(
                    FindVisualChildren<Button>(dock),
                    button => AutomationProperties.GetName(button) == "New chat");
                Assert.Null(window.FindName("ShortcutHints"));

                shell.ApplySnapshot(harness.ReadySnapshot());
                window.UpdateLayout();
                Assert.Equal("Ready", dock.EffectiveLabel);
                Assert.Equal("F8 Talk \u00B7 Hold F9 + Screenshot", dock.Detail);
                Assert.False(stop.IsEnabled);
                Assert.Equal("Stop speaking (CTRL+SHIFT+X)", stop.ToolTip);

                shell.ApplySnapshot(harness.ReadySnapshot() with
                {
                    State = UiState.Listening,
                    RecordingElapsedS = 2,
                });
                window.UpdateLayout();
                Assert.Equal("Listening \u00b7 0:02", dock.EffectiveLabel);
                Assert.Equal("Release to send", dock.Detail);
                Assert.False(stop.IsEnabled);

                shell.ApplySnapshot(harness.ReadySnapshot() with { State = UiState.Thinking });
                window.UpdateLayout();
                Assert.Equal("Thinking...", dock.EffectiveLabel);
                Assert.True(stop.IsEnabled);

                shell.ApplySnapshot(harness.ReadySnapshot() with
                {
                    State = UiState.Error,
                    Error = new UiErrorInfo { Title = "agy signed out", Message = "Sign in again" },
                });
                window.UpdateLayout();
                Assert.Equal("Error", dock.EffectiveLabel);
                Assert.Equal("agy signed out", dock.Detail);

                shell.ApplySnapshot(harness.ReadySnapshot() with { State = UiState.Starting });
                window.UpdateLayout();
                Assert.False(stop.IsEnabled);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Profile_tooltip_is_suppressed_while_profile_popup_is_open()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new WindowHarness();
            ShellViewModel shell = harness.Shell;
            var window = new MainWindow(shell);
            try
            {
                TestWindowPlacement.PositionOnSecondaryMonitor(window);
                window.Show();
                window.UpdateLayout();

                Button profile = FindNamed<Button>(window, "ProfileButton");
                Assert.Equal(shell.ActiveProfileDisplayName, profile.ToolTip);
                Assert.True(ToolTipService.GetIsEnabled(profile));

                shell.IsProfileMenuOpen = true;
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                window.UpdateLayout();
                Assert.Null(profile.ToolTip);
                Assert.False(ToolTipService.GetIsEnabled(profile));

                shell.IsProfileMenuOpen = false;
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                window.UpdateLayout();
                Assert.Equal(shell.ActiveProfileDisplayName, profile.ToolTip);
                Assert.True(ToolTipService.GetIsEnabled(profile));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void F10_preview_key_is_handled_unless_a_keybind_is_recording()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var harness = new WindowHarness();
            ShellViewModel shell = harness.Shell;
            var window = new MainWindow(shell);
            try
            {
                TestWindowPlacement.PositionOnSecondaryMonitor(window);
                window.Show();
                window.UpdateLayout();

                PresentationSource source = PresentationSource.FromVisual(window)
                    ?? throw new InvalidOperationException("Window presentation source unavailable.");
                var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.F10)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent,
                };
                window.RaiseEvent(args);
                Assert.True(args.Handled);

                shell.NavigateCommand.Execute("Settings");
                WaitForCompleted(shell.Settings.EnsureLoadedAsync());
                window.UpdateLayout();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                harness.Config.OnPatch = patch =>
                {
                    if (patch.Hotkeys?.PttClipboard is string clipboardBinding)
                    {
                        harness.Config.Config.Hotkeys.PttClipboard = clipboardBinding;
                    }

                    return new ConfigPatchResult
                    {
                        Config = ConfigService.ToView(harness.Config.Config),
                        RestartRequired = [],
                    };
                };

                KeybindFieldViewModel row = shell.Settings.HotkeyRows
                    .Single(item => item.Field == "ptt_clipboard");
                row.StartCommand.Execute(null);
                Assert.True(shell.Settings.Recorder.IsRecording);

                var recordingArgs = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.F10)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent,
                };
                window.RaiseEvent(recordingArgs);

                Assert.False(row.IsRecording);
                Assert.Null(row.Error);
                Assert.Equal("F10", row.Binding);
                Assert.True(recordingArgs.Handled);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Hotkey_diagnostics_window_applies_dark_title_bar()
    {
        StaTestApplication.RunOnSta(() =>
        {
            var window = new HotkeyDiagnosticsWindow(new HotkeyDiagnostics(), TimeSpan.FromSeconds(30));
            try
            {
                TestWindowPlacement.PositionOnSecondaryMonitor(window);
                window.Show();
                window.UpdateLayout();

                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                Assert.NotEqual(IntPtr.Zero, hwnd);
                int hr = DwmGetWindowAttribute(hwnd, 20, out int darkMode, sizeof(int));
                Assert.Equal(0, hr);
                Assert.NotEqual(0, darkMode);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    [Fact]
    public void MainWindow_defaults_to_tray_disabled_with_app_icon_and_exit_event()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var harness = new WindowHarness();
            ShellViewModel shell = harness.Shell;
            var window = new MainWindow(shell);
            try
            {
                TestWindowPlacement.PositionOnSecondaryMonitor(window);
                window.Show();
                window.UpdateLayout();

                Assert.Equal("Backseat", window.Title);
                Assert.NotNull(window.Icon);
                Assert.Equal(560, window.MinWidth);
                Assert.Equal(560, window.MinHeight);
                Assert.False(shell.MinimizeToTray);
                Assert.False(shell.CloseToTray);
                Assert.False(shell.TrayEnabled);
                Assert.False(window.IsHiddenToTray);

                Action handler = () => { };
                window.ExitRequested += handler;
                window.ExitRequested -= handler;

                window.WindowState = WindowState.Minimized;
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                Assert.True(window.IsVisible);
                Assert.False(window.IsHiddenToTray);
                window.WindowState = WindowState.Normal;

                window.DisposeTray();
                window.DisposeTray();
                Assert.False(window.IsHiddenToTray);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Restore_from_tray_preserves_maximized_window_state()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var harness = new WindowHarness();
            harness.Shell.ApplySnapshot(harness.ReadySnapshot() with
            {
                Ui = new UiSettingsView { MinimizeToTray = true },
            });
            var window = new MainWindow(harness.Shell);
            try
            {
                // WPF rejects Show() with ShowActivated=false when WindowState is Maximized
                // (exercised by RestoreFromTray below), so keep activation enabled on the secondary monitor.
                TestWindowPlacement.PositionOnSecondaryMonitor(window, allowActivation: true);
                window.Show();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

                window.WindowState = WindowState.Maximized;
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                Assert.Equal(WindowState.Maximized, window.WindowState);

                window.WindowState = WindowState.Minimized;
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                Assert.True(window.IsHiddenToTray);

                window.RestoreFromTray();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                Assert.False(window.IsHiddenToTray);
                Assert.Equal(WindowState.Maximized, window.WindowState);

                window.WindowState = WindowState.Normal;
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                window.WindowState = WindowState.Minimized;
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                Assert.True(window.IsHiddenToTray);

                window.RestoreFromTray();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                Assert.False(window.IsHiddenToTray);
                Assert.Equal(WindowState.Normal, window.WindowState);
            }
            finally
            {
                window.WindowState = WindowState.Normal;
                window.Close();
            }
        });
    }

    [Fact]
    public void Hotkey_diagnostics_dispose_from_background_thread_is_non_blocking()
    {
        StaTestApplication.RunOnSta(() =>
        {
            var launcher = new HotkeyDiagnosticsLauncher
            {
                ConfigureWindow = window => TestWindowPlacement.PositionOnSecondaryMonitor(window),
            };
            HotkeyDiagnosticsWindow? window = null;
            HashSet<HotkeyDiagnosticsWindow> existing = Application.Current!.Windows
                .OfType<HotkeyDiagnosticsWindow>()
                .ToHashSet();
            try
            {
                launcher.Show();
                window = Application.Current.Windows
                    .OfType<HotkeyDiagnosticsWindow>()
                    .Single(candidate => !existing.Contains(candidate));
                Assert.True(window.IsVisible);

                Task disposeTask = Task.Run(launcher.Dispose);
                Assert.True(
                    disposeTask.Wait(TimeSpan.FromSeconds(2)),
                    "Hotkey diagnostics dispose blocked on the UI dispatcher.");
                Assert.True(disposeTask.IsCompletedSuccessfully);

                StaTestApplication.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                Assert.False(window.IsVisible);
                Assert.DoesNotContain(
                    Application.Current.Windows.OfType<HotkeyDiagnosticsWindow>(),
                    candidate => ReferenceEquals(candidate, window));
            }
            finally
            {
                launcher.Dispose();
                window?.Close();
            }
        });
    }

    [Fact]
    public void Tray_menu_opens_and_closes_cleanly()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var harness = new WindowHarness();
            var window = new MainWindow(harness.Shell);
            try
            {
                TestWindowPlacement.PositionOnSecondaryMonitor(window);
                window.Show();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

                window.ShowTrayMenu();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                window.DisposeTray();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                Assert.False(window.IsHiddenToTray);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Parameterless_MainWindow_still_renders_dark_canvas_for_smoke()
    {
        StaTestApplication.RunOnSta(() =>
        {
            var window = new MainWindow();
            Assert.Equal("Backseat", window.Title);
            byte[] png = VisualFixture.RenderPng(window, VisualFixture.WideWidth, VisualFixture.WideHeight);
            Assert.True(png.Length > 8);
            Assert.Null(window.Shell);
        });
    }

    [Fact]
    public void MainWindow_binds_mute_state_and_toggle_command_on_both_status_docks()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var harness = new WindowHarness();
            ShellViewModel shell = harness.Shell;
            var window = new MainWindow(shell);
            try
            {
                TestWindowPlacement.PositionOnSecondaryMonitor(window);
                window.Show();
                window.UpdateLayout();

                StatusDockControl sidebar = FindNamed<StatusDockControl>(window, "SidebarStatusDock");
                StatusDockControl bottom = FindNamed<StatusDockControl>(window, "BottomStatusDock");
                Assert.False(shell.IsTtsMuted);
                Assert.False(sidebar.IsTtsMuted);
                Assert.False(bottom.IsTtsMuted);
                Assert.Same(shell.Live.ToggleMuteCommand, sidebar.ToggleMuteCommand);
                Assert.Same(shell.Live.ToggleMuteCommand, bottom.ToggleMuteCommand);

                shell.ApplySnapshot(harness.ReadySnapshot() with
                {
                    Ui = new UiSettingsView { TtsMuted = true },
                });
                window.UpdateLayout();

                Assert.True(shell.IsTtsMuted);
                Assert.True(sidebar.IsTtsMuted);
                Assert.True(bottom.IsTtsMuted);
                Assert.Equal("Unmute voice", sidebar.MuteTooltip);
                Assert.Equal("Unmute voice", bottom.MuteTooltip);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Tray_menu_shows_mute_or_unmute_item_reflecting_current_state()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var harness = new WindowHarness();
            ShellViewModel shell = harness.Shell;
            var window = new MainWindow(shell);
            try
            {
                TestWindowPlacement.PositionOnSecondaryMonitor(window);
                window.Show();
                StaTestApplication.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

                window.ShowTrayMenu();
                StaTestApplication.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                ContextMenu menu = window.CurrentTrayMenu
                    ?? throw new InvalidOperationException("Tray menu was not opened.");
                MenuItem mute = menu.Items
                    .OfType<MenuItem>()
                    .Single(item => string.Equals(item.Header as string, "Mute voice", StringComparison.Ordinal));
                Assert.Same(shell.Live.ToggleMuteCommand, mute.Command);
                Assert.True(mute.IsEnabled);

                window.DisposeTrayMenu();
                shell.ApplySnapshot(harness.ReadySnapshot() with
                {
                    Ui = new UiSettingsView { TtsMuted = true },
                });
                window.ShowTrayMenu();
                StaTestApplication.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                ContextMenu secondMenu = window.CurrentTrayMenu
                    ?? throw new InvalidOperationException("Tray menu was not reopened.");

                MenuItem unmute = secondMenu.Items
                    .OfType<MenuItem>()
                    .Single(item => string.Equals(item.Header as string, "Unmute voice", StringComparison.Ordinal));
                Assert.Same(shell.Live.ToggleMuteCommand, unmute.Command);
                Assert.True(unmute.IsEnabled);
            }
            finally
            {
                window.DisposeTray();
                window.Close();
            }
        });
    }

    [Fact]
    public void Tray_menu_conversation_item_tracks_active_state_and_starting_guard()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var harness = new WindowHarness();
            ShellViewModel shell = harness.Shell;
            var window = new MainWindow(shell);
            try
            {
                TestWindowPlacement.PositionOnSecondaryMonitor(window);
                window.Show();
                StaTestApplication.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

                window.ShowTrayMenu();
                ContextMenu menu = window.CurrentTrayMenu
                    ?? throw new InvalidOperationException("Tray menu was not opened.");
                List<MenuItem> items = menu.Items.OfType<MenuItem>().ToList();
                int conversationIndex = items.FindIndex(item =>
                    string.Equals(item.Header as string, "Talk to Backseat", StringComparison.Ordinal));
                int stopIndex = items.FindIndex(item =>
                    string.Equals(item.Header as string, "Stop Speaking", StringComparison.Ordinal));
                Assert.DoesNotContain(
                    items,
                    item => string.Equals(item.Header as string, "New Chat", StringComparison.Ordinal));
                Assert.True(conversationIndex >= 0, "Expected a conversation tray item.");
                Assert.True(stopIndex > conversationIndex, "Expected the conversation item before Stop Speaking.");

                MenuItem conversation = items[conversationIndex];
                Assert.Same(shell.Live.ToggleConversationCommand, conversation.Command);
                Assert.True(conversation.IsEnabled);

                window.DisposeTrayMenu();
                shell.ApplySnapshot(harness.ReadySnapshot() with { ConversationActive = true });
                window.ShowTrayMenu();
                ContextMenu activeMenu = window.CurrentTrayMenu
                    ?? throw new InvalidOperationException("Tray menu was not reopened.");
                MenuItem endItem = activeMenu.Items
                    .OfType<MenuItem>()
                    .Single(item => string.Equals(item.Header as string, "End Conversation", StringComparison.Ordinal));
                Assert.Same(shell.Live.ToggleConversationCommand, endItem.Command);
                Assert.True(endItem.IsEnabled);

                window.DisposeTrayMenu();
                shell.ApplySnapshot(harness.ReadySnapshot() with
                {
                    ConversationActive = true,
                    State = UiState.Starting,
                });
                window.ShowTrayMenu();
                ContextMenu startingMenu = window.CurrentTrayMenu
                    ?? throw new InvalidOperationException("Tray menu was not reopened while starting.");
                MenuItem startingItem = startingMenu.Items
                    .OfType<MenuItem>()
                    .Single(item => string.Equals(item.Header as string, "End Conversation", StringComparison.Ordinal));
                Assert.False(startingItem.IsEnabled);
            }
            finally
            {
                window.DisposeTray();
                window.Close();
            }
        });
    }

    [Fact]
    public void Escape_closes_lightbox_before_shell_escape_chain()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var harness = new WindowHarness();
            ShellViewModel shell = harness.Shell;
            var window = new MainWindow(shell);
            try
            {
                TestWindowPlacement.PositionOnSecondaryMonitor(window);
                window.Show();
                window.UpdateLayout();

                PresentationSource source = PresentationSource.FromVisual(window)
                    ?? throw new InvalidOperationException("Window presentation source unavailable.");
                byte[] png = Convert.FromBase64String(
                    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Wl6ZQAAAABJRU5ErkJggg==");
                shell.IsProfileMenuOpen = true;
                shell.Live.OpenAttachmentImage(new ImagePreview(png, "image/png", 1, 1), "Screenshot 1", "1600x900");
                window.UpdateLayout();

                ImageLightboxControl lightbox = FindNamed<ImageLightboxControl>(window, "ImageLightbox");
                Assert.True(lightbox.IsOpen);
                Assert.Equal("Screenshot 1 \u00b7 1600x900", lightbox.Caption);

                var first = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Escape)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent,
                };
                window.RaiseEvent(first);

                Assert.True(first.Handled);
                Assert.False(lightbox.IsOpen);
                Assert.True(shell.IsProfileMenuOpen);

                var second = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Escape)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent,
                };
                window.RaiseEvent(second);

                Assert.True(second.Handled);
                Assert.False(shell.IsProfileMenuOpen);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void ImageLightbox_spans_bottom_dock_row_at_compact_width()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var harness = new WindowHarness();
            ShellViewModel shell = harness.Shell;
            var window = new MainWindow(shell);
            try
            {
                TestWindowPlacement.PositionOnSecondaryMonitor(window);
                window.Width = VisualFixture.CompactWidth;
                window.Height = VisualFixture.CompactHeight;
                window.Show();
                window.UpdateLayout();
                shell.UpdateWidth(VisualFixture.CompactWidth);
                shell.ApplySnapshot(harness.ReadySnapshot());
                window.UpdateLayout();

                Border bottomDock = FindNamed<Border>(window, "BottomDockHost");
                Assert.Equal(Visibility.Visible, bottomDock.Visibility);
                Assert.True(bottomDock.ActualHeight > 0);

                byte[] png = Convert.FromBase64String(
                    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Wl6ZQAAAABJRU5ErkJggg==");
                shell.Live.OpenAttachmentImage(
                    new ImagePreview(png, "image/png", 1, 1),
                    "Screenshot 1",
                    "1600x900");
                window.UpdateLayout();

                ImageLightboxControl lightbox = FindNamed<ImageLightboxControl>(window, "ImageLightbox");
                Grid root = Assert.IsType<Grid>(window.Content);
                Assert.Equal(2, Grid.GetRowSpan(lightbox));
                Assert.Equal(Visibility.Visible, lightbox.Visibility);
                Assert.Equal(root.ActualHeight, lightbox.ActualHeight, 1.0);
                Assert.True(
                    lightbox.ActualHeight > bottomDock.ActualHeight,
                    $"Lightbox height {lightbox.ActualHeight} did not span bottom dock {bottomDock.ActualHeight}.");
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void ProfilePopup_shows_manage_profiles_button_and_opens_settings_profiles_section()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new WindowHarness();
            ShellViewModel shell = harness.Shell;
            var window = new MainWindow(shell);
            try
            {
                TestWindowPlacement.PositionOnSecondaryMonitor(window);
                window.Show();
                window.UpdateLayout();

                shell.IsProfileMenuOpen = true;
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                window.UpdateLayout();

                Button manage = FindManageProfilesButton(window);
                Assert.Equal("+ Manage profiles...", manage.Content);
                Assert.Equal("Manage profiles", AutomationProperties.GetName(manage));
                Assert.Equal("Create, edit, or delete game profiles", manage.ToolTip);
                Assert.Same(shell.OpenProfilesSettingsCommand, manage.Command);

                int requests = 0;
                shell.Settings.ProfilesSectionRequested += (_, _) => requests++;
                manage.Command.Execute(null);
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                window.UpdateLayout();

                Assert.False(shell.IsProfileMenuOpen);
                Assert.Equal(AppView.Settings, shell.ActiveView);
                Assert.Equal(1, requests);
                var host = FindNamed<ContentControl>(window, "ViewHost");
                Assert.IsType<SettingsView>(host.Content);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static Button FindManageProfilesButton(Window window)
    {
        if (window.FindName("ManageProfilesButton") is Button named)
        {
            return named;
        }

        var popup = Assert.IsType<Popup>(window.FindName("ProfilePopup"));
        DependencyObject? content = popup.Child;
        Assert.NotNull(content);
        return FindVisualChildren<Button>(content!)
            .First(button => string.Equals(
                AutomationProperties.GetName(button),
                "Manage profiles",
                StringComparison.Ordinal));
    }

    private static IEnumerable<(string ViewName, AppView View, Type ViewType)> Views()
    {
        yield return ("Live", AppView.Live, typeof(LiveView));
        yield return ("Character", AppView.Character, typeof(CharacterView));
        yield return ("Settings", AppView.Settings, typeof(SettingsView));
    }

    [Fact]
    public void Escape_inside_open_combobox_does_not_exit_settings_subpage()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var harness = new WindowHarness();
            ShellViewModel shell = harness.Shell;
            var window = new MainWindow(shell);
            try
            {
                TestWindowPlacement.PositionOnSecondaryMonitor(window);
                window.Show();
                window.UpdateLayout();

                shell.NavigateCommand.Execute("Settings");
                WaitForCompleted(shell.Settings.EnsureLoadedAsync());
                shell.Settings.OpenSection(SettingsSection.VoiceAndAudio);
                window.UpdateLayout();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

                var settingsView = FindVisualChildren<SettingsView>(window).Single();
                var combo = FindVisualChildren<ComboBox>(settingsView)
                    .First(c => string.Equals(AutomationProperties.GetName(c), "Recording mode", StringComparison.Ordinal));
                combo.IsDropDownOpen = true;
                window.UpdateLayout();

                PresentationSource source = PresentationSource.FromVisual(window)!;
                var escapeArgs = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Escape)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent,
                };
                combo.RaiseEvent(escapeArgs);

                Assert.Equal(SettingsSection.VoiceAndAudio, shell.Settings.ActiveSection);
                combo.IsDropDownOpen = false;
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void MainWindow_render_allows_wide_layout_beyond_virtual_screen_width()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new WindowHarness();
            ShellViewModel shell = harness.Shell;
            shell.ApplySnapshot(harness.ReadySnapshot());
            var window = new MainWindow(shell);
            try
            {
                TestWindowPlacement.PositionOnSecondaryMonitor(window);
                window.Show();
                window.UpdateLayout();
                FrameworkElement initialContent = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
                double nonClientWidth = initialContent.ActualWidth > 0
                    ? Math.Max(0.0, window.ActualWidth - initialContent.ActualWidth)
                    : 0.0;

                int targetWidth = Math.Max(
                    VisualFixture.WideWidth,
                    (int)Math.Ceiling(SystemParameters.VirtualScreenWidth) + 256);
                byte[] png = VisualFixture.RenderPng(window, targetWidth, VisualFixture.WideHeight);

                Assert.True(png.Length > 8);
                FrameworkElement rootContent = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
                double expectedContentWidth = Math.Max(1.0, targetWidth - nonClientWidth);
                Assert.True(
                    rootContent.ActualWidth >= expectedContentWidth - 1.0,
                    $"Expected root content ActualWidth >= {expectedContentWidth - 1.0}, got {rootContent.ActualWidth} (VirtualScreenWidth={SystemParameters.VirtualScreenWidth}, nonClientWidth={nonClientWidth}).");
                Assert.Equal(AdaptiveState.Wide, shell.Adaptive);
                Assert.Equal(AdaptiveState.Wide, shell.Live.Adaptive);
                Border sidebar = FindNamed<Border>(window, "SidebarBorder");
                Assert.Equal(224.0, sidebar.ActualWidth, 1.0);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void MainWindow_render_keeps_shell_and_live_adaptive_wide_when_clamped_below_wide_min_width()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new WindowHarness();
            ShellViewModel shell = harness.Shell;
            shell.ApplySnapshot(harness.ReadySnapshot());
            shell.NavigateCommand.Execute(nameof(AppView.Live));
            shell.CompanionOpen = true;
            var window = new MainWindow(shell);
            try
            {
                // Simulate a 1024x768 CI runner where WPF clamps the top-level window
                // below AdaptiveStateHelper.WideMinWidth (1100px) and below height 800.
                TestWindowPlacement.PositionOnSecondaryMonitor(window);
                window.MaxWidth = 1024;
                window.MaxHeight = 768;
                window.Width = 1024;
                window.Height = 768;
                window.Show();
                window.UpdateLayout();

                Assert.True(window.ActualWidth <= 1024.0 + 1.0);
                Assert.Equal(AdaptiveState.Medium, shell.Adaptive);
                Assert.Equal(AdaptiveState.Medium, shell.Live.Adaptive);

                FrameworkElement initialContent = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
                double nonClientWidth = initialContent.ActualWidth > 0
                    ? Math.Max(0.0, window.ActualWidth - initialContent.ActualWidth)
                    : 0.0;

                Border sidebar = FindNamed<Border>(window, "SidebarBorder");
                ContentControl host = FindNamed<ContentControl>(window, "ViewHost");
                LiveView liveView = Assert.IsType<LiveView>(host.Content);
                Border companionHost = FindVisualChildren<Border>(liveView)
                    .First(border => border.Name == "CompanionHost");
                Border drawerHost = FindVisualChildren<Border>(liveView)
                    .First(border => border.Name == "CompanionDrawerHost");

                foreach ((int width, int height, AdaptiveState expected, double sidebarWidth, double companionWidth, bool inlineLayout) in new[]
                         {
                             (VisualFixture.WideWidth, VisualFixture.WideHeight, AdaptiveState.Wide, 224.0, 320.0, true),
                             (960, 800, AdaptiveState.Medium, 200.0, 320.0, true),
                             (760, 800, AdaptiveState.Narrow, 64.0, 260.0, false),
                             (VisualFixture.CompactWidth, VisualFixture.CompactHeight, AdaptiveState.Compact, 56.0, 260.0, false),
                         })
                {
                    shell.CompanionOpen = true;
                    byte[] png = VisualFixture.RenderPng(window, width, height);

                    Assert.True(png.Length > 8);
                    Assert.True(window.ActualWidth <= 1024.0 + 1.0);
                    FrameworkElement rootContent = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
                    double expectedContentWidth = Math.Max(1.0, width - nonClientWidth);
                    Assert.True(
                        rootContent.ActualWidth >= expectedContentWidth - 1.0,
                        $"Expected root content ActualWidth >= {expectedContentWidth - 1.0} at {width}x{height}, got {rootContent.ActualWidth} (nonClientWidth={nonClientWidth}).");
                    Assert.Equal(expected, shell.Adaptive);
                    Assert.Equal(shell.Adaptive, shell.Live.Adaptive);
                    Assert.Equal(sidebarWidth, sidebar.ActualWidth, 1.0);
                    Assert.Equal(companionWidth, shell.Live.CompanionWidth);

                    if (inlineLayout)
                    {
                        Assert.Equal(companionWidth, companionHost.ActualWidth, 1.0);
                    }
                    else
                    {
                        Assert.Equal(shell.Live.CompanionDrawerWidth, drawerHost.ActualWidth, 1.0);
                    }
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static void WaitForCompleted(Task task)
    {
        task.GetAwaiter().GetResult();
    }

    private static T FindNamed<T>(FrameworkElement root, string name)
        where T : DependencyObject
    {
        object? found = root.FindName(name);
        if (found is T typed)
        {
            return typed;
        }

        T? child = FindVisualChildren<T>(root).FirstOrDefault();
        return child ?? throw new InvalidOperationException($"Named element '{name}' was not found.");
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

            foreach (T descendant in FindVisualChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private static void RunWithBindingTrace(Action action)
    {
        StaTestApplication.RunOnSta(() =>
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
        });
    }

    private sealed class BindingTraceListener : TraceListener
    {
        public List<string> Messages { get; } = [];

        public override void Write(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Messages.Add(message);
            }
        }

        public override void WriteLine(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Messages.Add(message);
            }
        }

        public override void TraceEvent(
            TraceEventCache? eventCache,
            string? source,
            TraceEventType eventType,
            int id,
            string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Messages.Add(message);
            }
        }
    }

    internal sealed class WindowHarness : IDisposable
    {
        private readonly ImmediateUiDispatcher _dispatcher = new();
        private readonly UiEventBus _bus;

        public WindowHarness()
        {
            Toasts = new ToastService(_dispatcher, timerFactory: (_, _) => new NoopTimer());
            Config = new AppTestConfigService();
            Orchestrator = new AppTestOrchestrator();
            Profiles = new AppTestProfileDocumentService();
            Profiles.Documents["poe2"] = new ProfileDocument
            {
                Key = "poe2",
                DisplayName = "Path of Exile 2",
                PromptFile = "profiles/poe2.md",
                Content = "## Act 1\n### Gear\n- **Weapon**: Rare wand with steady damage\n## Act 2\n### Skills\n- **Bonestorm**: Use on bosses",
            };
            Guides = new AppTestGuideService
            {
                Guides =
                [
                    new GuideSummary
                    {
                        Id = "starter",
                        Name = "Act 1 Starter",
                        Source = "profiles/poe2.md",
                        SizeBytes = 512,
                        IsActive = true,
                    },
                ],
            };
            AudioDevices = new AppTestAudioDeviceService();
            Clipboard = new AppTestClipboard();
            Memory = new AppTestMemoryService
            {
                ViewResult = Poe2Memory(),
                GearSlotsResult = GearSlots(),
            };
            _bus = new UiEventBus(ReadySnapshot());

            ShellViewModel? shell = null;
            Live = new LiveViewModel(
                _dispatcher,
                Toasts,
                Orchestrator,
                Memory,
                Clipboard,
                () => shell?.ShowCharacterNotes(),
                slot => shell?.ShowCharacterGearSlot(slot),
                () => true);
            Character = new CharacterViewModel(
                _dispatcher,
                Toasts,
                Orchestrator,
                Memory,
                Clipboard,
                _bus);
            GuidesVm = new GuidesViewModel(
                _dispatcher,
                Toasts,
                Profiles,
                Guides,
                () => []);
            Settings = new SettingsViewModel(
                _dispatcher,
                Toasts,
                Config,
                AudioDevices);
            shell = new ShellViewModel(
                _dispatcher,
                Toasts,
                Orchestrator,
                Config,
                Profiles,
                Guides,
                AudioDevices,
                Clipboard,
                Memory,
                Live,
                Character,
                GuidesVm,
                Settings);
            Shell = shell;
            Shell.ApplySnapshot(ReadySnapshot());
        }

        public ToastService Toasts { get; }

        public AppTestConfigService Config { get; }

        public AppTestOrchestrator Orchestrator { get; }

        public AppTestProfileDocumentService Profiles { get; }

        public AppTestGuideService Guides { get; }

        public AppTestAudioDeviceService AudioDevices { get; }

        public AppTestClipboard Clipboard { get; }

        public AppTestMemoryService Memory { get; }

        public LiveViewModel Live { get; }

        public CharacterViewModel Character { get; }

        public GuidesViewModel GuidesVm { get; }

        public SettingsViewModel Settings { get; }

        public ShellViewModel Shell { get; }

        public UiSnapshot ReadySnapshot()
        {
            return new UiSnapshot
            {
                State = UiState.Ready,
                Detail = "F8 Talk \u00B7 Hold F9 + Screenshot",
                ActiveProfile = "poe2",
                Profiles =
                [
                    new ProfileSummary { Key = "poe2", DisplayName = "Path of Exile 2" },
                    new ProfileSummary { Key = "general", DisplayName = "General Gaming" },
                ],
                TurnCount = 0,
                MaxTurns = 20,
                Memory = Poe2Memory(),
                GearSlots = GearSlots(),
                Engine = new EngineStatus
                {
                    SttReady = true,
                    TtsReady = true,
                    LlmReady = true,
                    ClientLogReady = true,
                    SttModel = "whisper-large-v3-turbo",
                    TtsVoice = "af_heart",
                    LlmModel = "gemini-4-neon-low",
                    Device = "cuda",
                },
                ClientLog = new ClientLogState
                {
                    Connected = true,
                    Zone = "Lioneye's Watch",
                    AreaLevel = 4,
                    Character = "Herrocem",
                    Level = 12,
                },
                Hotkeys = new HotkeysConfigView(),
            };
        }

        public IReadOnlyList<UiSnapshot> LiveStates()
        {
            UiSnapshot ready = ReadySnapshot();
            TurnRecord turn = new()
            {
                TurnId = "turn-1",
                Question = "Which wand is better?",
                Answer = "The new wand gives more spell damage, keep it.",
                Mode = PttMode.Vision,
                Status = "done",
                Model = "gemini-4-neon-low",
                TotalMs = 1200,
                Attachments = [new AttachmentSummary { Kind = "image", Label = "Screenshot 1", Detail = "1600x900" }],
            };
            return
            [
                ready with
                {
                    State = UiState.Starting,
                    Detail = "Warming up Kokoro TTS",
                    Engine = new EngineStatus
                    {
                        ClientLogReady = true,
                        SttReady = true,
                        TtsReady = false,
                        LlmReady = false,
                        SttModel = "whisper-large-v3-turbo",
                        TtsVoice = "af_heart",
                        LlmModel = "gemini-4-neon-low",
                        Device = "cuda",
                    },
                },
                ready with { State = UiState.Ready, Turns = [] },
                ready with
                {
                    State = UiState.Listening,
                    Mode = PttMode.Clipboard,
                    Detail = "Hold F10 PTT",
                    MicLevel = 0.6,
                    RecordingElapsedS = 12,
                },
                ready with { State = UiState.Thinking, Detail = "Transcribing audio" },
                ready with { State = UiState.Speaking, Detail = "Answer playing" },
                ready with
                {
                    State = UiState.Ready,
                    TurnCount = 1,
                    Turns = [turn],
                },
                ready with
                {
                    State = UiState.Error,
                    Error = new UiErrorInfo
                    {
                        Code = "turn_failed",
                        Title = "Backseat could not respond",
                        Message = "The backend returned an error.",
                        Hint = "Check agy auth or retry your question.",
                        Recoverable = true,
                    },
                },
            ];
        }

        public static MemoryView Poe2Memory() => new()
        {
            Profile = "poe2",
            SchemaKey = "poe2",
            Rev = 4,
            Sections = ["gear", "skills", "passives", "character", "goals", "notes"],
            Character = new CharacterInfoView
            {
                Name = "Herrocem",
                CharClass = "Witch",
                Ascendancy = "Lich",
                Level = 42,
                League = "Standard",
            },
            Passives = new PassivesView(),
            Goals = [new GoalView { Id = "g1", Text = "Reach level 45", Done = false }],
            Notes = [new NoteView { Id = "n1", Text = "Watch chaos resistance", CreatedAt = "2026-12-16T14:00:00Z" }],
        };

        public static IReadOnlyList<GearSlotInfo> GearSlots() =>
        [
            new GearSlotInfo
            {
                Slot = "Helmet",
                Occupied = true,
                Name = "Crown of the Inward Eye",
                BaseType = "Prophet Crown",
                ItemClass = "Helmet",
                Rarity = "rare",
                RawText = "Crown of the Inward Eye",
            },
            new GearSlotInfo
            {
                Slot = "Weapon",
                Occupied = true,
                Name = "Brimstone Weaver",
                BaseType = "Wand",
                ItemClass = "Wand",
                Rarity = "rare",
                RawText = "Brimstone Weaver",
                SummaryLines = ["+2 to Level of all Chaos Spell Skills", "32% increased Spell Damage"],
            },
        ];

        public void Dispose()
        {
            Shell.Dispose();
            Character.Dispose();
            Toasts.Dispose();
        }

        private sealed class NoopTimer : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
