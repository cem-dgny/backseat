using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Tests.Services;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Backseat.Core.State;
using Backseat.Windows.Capture;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class MainWindowWindowStateStaTests
{
    [Fact]
    public void MainWindow_applies_saved_bounds_clamps_and_restores_companion_visibility()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            var store = new UiWindowStateStore(temp.Root);
            Assert.True(store.Save(new UiWindowState
            {
                Left = 100,
                Top = 80,
                Width = 1280,
                Height = 800,
                WindowState = "normal",
                CompanionVisible = false,
                ActiveProfile = "general",
            }));
            using var harness = new MainWindowStaTests.WindowHarness();
            var provider = new FakeWorkAreaProvider(new MonitorWorkArea(0, 0, 100000, 100000, true));
            var window = new MainWindow(harness.Shell, store, provider.GetWorkAreas);
            try
            {
                Assert.True(provider.Calls >= 1);
                Assert.Equal(WindowStartupLocation.Manual, window.WindowStartupLocation);
                Assert.Equal(100, window.Left);
                Assert.Equal(80, window.Top);
                Assert.Equal(1280, window.Width);
                Assert.Equal(800, window.Height);
                Assert.False(harness.Shell.CompanionOpen);
                Assert.False(harness.Shell.Live.IsCompanionOpen);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void MainWindow_clamps_offscreen_saved_bounds_into_primary_work_area()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            var store = new UiWindowStateStore(temp.Root);
            Assert.True(store.Save(new UiWindowState
            {
                Left = 5000,
                Top = 5000,
                Width = 1280,
                Height = 800,
                WindowState = "normal",
            }));
            using var harness = new MainWindowStaTests.WindowHarness();
            var provider = new FakeWorkAreaProvider(new MonitorWorkArea(0, 0, 2000, 1200, true, 1.0, 1.0));
            var window = new MainWindow(harness.Shell, store, provider.GetWorkAreas);
            try
            {
                // Legacy state is in DIPs; an explicit 1.0 provider scale keeps
                // the expected clamp independent of the live display DPI.
                var area = new WorkArea(0, 0, 2000, 1200, true);
                WindowRect expected = WindowPlacementClamper.Clamp(
                    new WindowRect(5000, 5000, 1280, 800),
                    [area],
                    560,
                    560);

                Assert.Equal(WindowStartupLocation.Manual, window.WindowStartupLocation);
                Assert.Equal(expected.Left, window.Left);
                Assert.Equal(expected.Top, window.Top);
                Assert.Equal(expected.Width, window.Width);
                Assert.Equal(expected.Height, window.Height);
                Assert.True(window.Left >= 0);
                Assert.True(window.Top >= 0);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void MainWindow_maximizes_after_load_and_saves_restore_bounds()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            var store = new UiWindowStateStore(temp.Root);
            Assert.True(store.Save(new UiWindowState
            {
                Left = 100,
                Top = 80,
                Width = 800,
                Height = 600,
                WindowState = "maximized",
            }));
            using var harness = new MainWindowStaTests.WindowHarness();
            var provider = new FakeWorkAreaProvider(
                new MonitorWorkArea(0, 0, 100000, 100000, true));
            var window = new MainWindow(harness.Shell, store, provider.GetWorkAreas);
            try
            {
                window.ShowInTaskbar = false;
                window.ShowActivated = false;
                window.Show();
                PumpDispatcher();

                Assert.Equal(WindowState.Maximized, window.WindowState);

                DpiScale dpi = VisualTreeHelper.GetDpi(window);
                double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
                double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

                window.FlushWindowState();
                UiWindowState saved = store.Load().State;

                Assert.Equal("maximized", saved.WindowState);
                Assert.Equal((int)Math.Round(100 * scaleX), saved.Left);
                Assert.Equal((int)Math.Round(80 * scaleY), saved.Top);
                Assert.Equal((int)Math.Round(800 * scaleX), saved.Width);
                Assert.Equal((int)Math.Round(600 * scaleY), saved.Height);
            }
            finally
            {
                window.WindowState = WindowState.Normal;
                window.Close();
            }
        });
    }

    [Fact]
    public void MainWindow_debounces_bounds_changes_and_flushes_synchronously()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            var store = new UiWindowStateStore(temp.Root);
            using var harness = new MainWindowStaTests.WindowHarness();
            var provider = new FakeWorkAreaProvider(new MonitorWorkArea(0, 0, 100000, 100000, true));
            var window = new MainWindow(harness.Shell, store, provider.GetWorkAreas);
            try
            {
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.ShowInTaskbar = false;
                window.ShowActivated = false;
                window.Left = 100;
                window.Top = 80;
                window.Width = 800;
                window.Height = 600;
                window.Show();
                PumpDispatcher();
                DpiScale dpi = VisualTreeHelper.GetDpi(window);
                double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;

                window.FlushWindowState();
                File.Delete(store.StatePath);
                Assert.False(File.Exists(store.StatePath));

                window.Left = 120;
                PumpDispatcher();
                Assert.False(File.Exists(store.StatePath));

                WaitUntil(() => File.Exists(store.StatePath));
                UiWindowState debounced = store.Load().State;
                Assert.Equal((int)Math.Round(120 * scaleX), debounced.Left);

                window.Left = 140;
                PumpDispatcher();
                window.FlushWindowState();
                Assert.Equal((int)Math.Round(140 * scaleX), store.Load().State.Left);

                window.Left = 160;
                PumpDispatcher();
                window.Close();
                UiWindowState closed = store.Load().State;
                Assert.Equal((int)Math.Round(160 * scaleX), closed.Left);
            }
            finally
            {
                if (window.IsLoaded)
                {
                    window.Close();
                }
            }
        });
    }

    [Fact]
    public void MainWindow_corrupt_window_state_falls_back_to_defaults_without_throwing()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            temp.WriteFile(".backseat-ui-state.json", "{ not valid json");
            var store = new UiWindowStateStore(temp.Root);
            using var harness = new MainWindowStaTests.WindowHarness();
            var provider = new FakeWorkAreaProvider(new MonitorWorkArea(0, 0, 1920, 1080, true));

            var window = new MainWindow(harness.Shell, store, provider.GetWorkAreas);
            try
            {
                Assert.Equal(WindowStartupLocation.CenterScreen, window.WindowStartupLocation);
                Assert.Equal(1280, window.Width);
                Assert.Equal(800, window.Height);
                Assert.Equal(0, provider.Calls);
                Assert.True(harness.Shell.CompanionOpen);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void MainWindow_persists_companion_visibility_and_active_profile_changes()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            var store = new UiWindowStateStore(temp.Root);
            Assert.True(store.Save(new UiWindowState
            {
                CompanionVisible = false,
                ActiveProfile = "general",
            }));
            using var harness = new MainWindowStaTests.WindowHarness();
            var provider = new FakeWorkAreaProvider(new MonitorWorkArea(0, 0, 100000, 100000, true));
            var window = new MainWindow(harness.Shell, store, provider.GetWorkAreas);
            try
            {
                Assert.False(harness.Shell.CompanionOpen);

                harness.Shell.Live.ToggleCompanionCommand.Execute(null);
                Assert.True(harness.Shell.CompanionOpen);
                window.FlushWindowState();
                UiWindowState saved = store.Load().State;
                Assert.True(saved.CompanionVisible);

                harness.Shell.ApplySnapshot(harness.ReadySnapshot() with
                {
                    ActiveProfile = "general",
                });
                Assert.Equal("general", harness.Shell.ActiveProfileKey);
                window.FlushWindowState();
                Assert.Equal("general", store.Load().State.ActiveProfile);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void MainWindow_restores_legacy_dip_state_on_secondary_monitor_with_mixed_dpi()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            var store = new UiWindowStateStore(temp.Root);
            Assert.True(store.Save(new UiWindowState
            {
                Left = 1400,
                Top = 100,
                Width = 800,
                Height = 700,
                WindowState = "normal",
                PhysicalBounds = false,
            }));
            using var harness = new MainWindowStaTests.WindowHarness();
            var provider = MixedDpiWorkAreaProvider();
            var window = new MainWindow(harness.Shell, store, provider.GetWorkAreas);
            try
            {
                Assert.Equal(WindowStartupLocation.Manual, window.WindowStartupLocation);
                Assert.Equal(1400.0, window.Left, 3);
                Assert.Equal(100.0, window.Top, 3);
                Assert.Equal(800.0, window.Width, 3);
                Assert.Equal(700.0, window.Height, 3);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void MainWindow_restores_physical_bounds_on_secondary_monitor_with_mixed_dpi()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            var store = new UiWindowStateStore(temp.Root);
            Assert.True(store.Save(new UiWindowState
            {
                Left = 2200,
                Top = 100,
                Width = 1200,
                Height = 900,
                WindowState = "normal",
                PhysicalBounds = true,
            }));
            using var harness = new MainWindowStaTests.WindowHarness();
            var provider = MixedDpiWorkAreaProvider();
            var window = new MainWindow(harness.Shell, store, provider.GetWorkAreas);
            try
            {
                Assert.Equal(WindowStartupLocation.Manual, window.WindowStartupLocation);
                Assert.Equal(2200.0 / 1.5, window.Left, 3);
                Assert.Equal(100.0 / 1.5, window.Top, 3);
                Assert.Equal(1200.0 / 1.5, window.Width, 3);
                Assert.Equal(900.0 / 1.5, window.Height, 3);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void MainWindow_clamps_physical_bounds_against_secondary_monitor_in_physical_space()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            var store = new UiWindowStateStore(temp.Root);
            Assert.True(store.Save(new UiWindowState
            {
                Left = 3500,
                Top = 2000,
                Width = 1200,
                Height = 900,
                WindowState = "normal",
                PhysicalBounds = true,
            }));
            using var harness = new MainWindowStaTests.WindowHarness();
            var provider = MixedDpiWorkAreaProvider();
            var window = new MainWindow(harness.Shell, store, provider.GetWorkAreas);
            try
            {
                Assert.Equal(WindowStartupLocation.Manual, window.WindowStartupLocation);
                Assert.Equal(2640.0 / 1.5, window.Left, 3);
                Assert.Equal(1260.0 / 1.5, window.Top, 3);
                Assert.Equal(1200.0 / 1.5, window.Width, 3);
                Assert.Equal(900.0 / 1.5, window.Height, 3);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void MainWindow_preserves_dismissed_player_profile_prompts_when_saving_window_state()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            var store = new UiWindowStateStore(temp.Root);
            Assert.True(store.Save(new UiWindowState
            {
                Left = 100,
                Top = 80,
                Width = 800,
                Height = 600,
                WindowState = "normal",
                DismissedPlayerProfilePrompts = ["poe2", "general"],
            }));
            using var harness = new MainWindowStaTests.WindowHarness();
            var provider = new FakeWorkAreaProvider(new MonitorWorkArea(0, 0, 100000, 100000, true));
            var window = new MainWindow(harness.Shell, store, provider.GetWorkAreas);
            try
            {
                window.ShowInTaskbar = false;
                window.ShowActivated = false;
                window.Show();
                PumpDispatcher();

                // Simulate a prompt dismissal persisted after the window loaded.
                UiWindowState current = store.Load().State;
                Assert.True(store.Save(current with
                {
                    DismissedPlayerProfilePrompts = ["poe2", "general", "hc"],
                }));

                DpiScale dpi = VisualTreeHelper.GetDpi(window);
                double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
                double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

                window.Left = 120;
                window.Top = 90;
                window.Width = 900;
                window.Height = 650;
                PumpDispatcher();
                window.FlushWindowState();

                UiWindowState flushed = store.Load().State;
                Assert.Equal((int)Math.Round(120 * scaleX), flushed.Left);
                Assert.Equal((int)Math.Round(90 * scaleY), flushed.Top);
                Assert.Equal((int)Math.Round(900 * scaleX), flushed.Width);
                Assert.Equal((int)Math.Round(650 * scaleY), flushed.Height);
                Assert.Equal(["poe2", "general", "hc"], flushed.DismissedPlayerProfilePrompts);

                window.Left = 140;
                PumpDispatcher();
                window.Close();

                UiWindowState closed = store.Load().State;
                Assert.Equal((int)Math.Round(140 * scaleX), closed.Left);
                Assert.Equal(["poe2", "general", "hc"], closed.DismissedPlayerProfilePrompts);
            }
            finally
            {
                if (window.IsLoaded)
                {
                    window.Close();
                }
            }
        });
    }

    [Fact]
    public void MainWindow_persists_and_restores_companion_width_and_preserves_dismissed_prompts()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            var store = new UiWindowStateStore(temp.Root);
            Assert.True(store.Save(new UiWindowState
            {
                Left = 100,
                Top = 80,
                Width = 1280,
                Height = 800,
                WindowState = "normal",
                CompanionVisible = true,
                CompanionWidth = 440,
                ActiveProfile = "poe2",
                DismissedPlayerProfilePrompts = ["poe2", "general"],
            }));
            using var harness = new MainWindowStaTests.WindowHarness();
            var provider = new FakeWorkAreaProvider(new MonitorWorkArea(0, 0, 100000, 100000, true));
            var window = new MainWindow(harness.Shell, store, provider.GetWorkAreas);
            try
            {
                Assert.Equal(440, harness.Shell.Live.CompanionWidth);

                harness.Shell.Live.SetCompanionWidth(380);
                window.FlushWindowState();
                UiWindowState flushed = store.Load().State;
                Assert.Equal(380, flushed.CompanionWidth);
                Assert.Equal(["poe2", "general"], flushed.DismissedPlayerProfilePrompts);

                harness.Shell.Live.SetCompanionWidth(410);
                window.Close();
                UiWindowState closed = store.Load().State;
                Assert.Equal(410, closed.CompanionWidth);
                Assert.Equal(["poe2", "general"], closed.DismissedPlayerProfilePrompts);
            }
            finally
            {
                if (window.IsLoaded)
                {
                    window.Close();
                }
            }
        });
    }

    [Fact]
    public void MainWindow_left_rail_has_three_items_on_poe2_and_two_on_generic()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var harness = new MainWindowStaTests.WindowHarness();
            var window = new MainWindow(harness.Shell);
            try
            {
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.ShowInTaskbar = false;
                window.ShowActivated = false;
                window.Left = -32000;
                window.Top = -32000;
                window.Show();
                PumpDispatcher();

                Assert.Null(window.FindName("NavGuides"));
                var navLive = Assert.IsAssignableFrom<FrameworkElement>(window.FindName("NavLive"));
                var navCharacter = Assert.IsAssignableFrom<FrameworkElement>(window.FindName("NavCharacter"));
                var navSettings = Assert.IsAssignableFrom<FrameworkElement>(window.FindName("NavSettings"));

                Assert.Equal(Visibility.Visible, navLive.Visibility);
                Assert.Equal(Visibility.Visible, navCharacter.Visibility);
                Assert.Equal(Visibility.Visible, navSettings.Visibility);

                harness.Shell.Navigate(AppView.Character);
                Assert.Equal(AppView.Character, harness.Shell.ActiveView);

                harness.Shell.ApplySnapshot(harness.ReadySnapshot() with
                {
                    ActiveProfile = "general",
                    Memory = new MemoryView
                    {
                        Profile = "general",
                        SchemaKey = "generic",
                    },
                });
                PumpDispatcher();

                Assert.Equal(Visibility.Visible, navLive.Visibility);
                Assert.Equal(Visibility.Collapsed, navCharacter.Visibility);
                Assert.Equal(Visibility.Visible, navSettings.Visibility);
                Assert.Equal(AppView.Live, harness.Shell.ActiveView);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Closed_MainWindow_detaches_shell_listeners_and_does_not_rearm_save_timer()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            var fileStore = new CountingFileStore();
            var store = new UiWindowStateStore(temp.Root, fileStore);
            using var harness = new MainWindowStaTests.WindowHarness();
            var provider = new FakeWorkAreaProvider(new MonitorWorkArea(0, 0, 1920, 1080, true));
            var window = new MainWindow(harness.Shell, store, provider.GetWorkAreas);
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
            window.Left = -32000;
            window.Top = -32000;
            window.Width = 900;
            window.Height = 700;
            window.Show();
            PumpDispatcher();
            window.Close();
            PumpDispatcher();

            int writesAfterClose = fileStore.Writes;
            harness.Shell.CompanionOpen = !harness.Shell.CompanionOpen;
            harness.Shell.Live.IsCompanionOpen = !harness.Shell.Live.IsCompanionOpen;
            PumpDispatcher();

            Assert.Equal(writesAfterClose, fileStore.Writes);
            FieldInfo? timerField = typeof(MainWindow).GetField(
                "_windowStateSaveTimer",
                BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo? shellField = typeof(MainWindow).GetField(
                "_shell",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(timerField);
            Assert.NotNull(shellField);
            Assert.Null(timerField!.GetValue(window));
            Assert.Null(shellField!.GetValue(window));
        });
    }

    private static FakeWorkAreaProvider MixedDpiWorkAreaProvider()
    {
        return new FakeWorkAreaProvider(
            new MonitorWorkArea(0, 0, 1920, 1080, true, 1.0, 1.0),
            new MonitorWorkArea(1920, 0, 3840, 2160, false, 1.5, 1.5));
    }

    private static void PumpDispatcher()
    {
        StaTestApplication.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
    }

    private static void WaitUntil(Func<bool> condition, int timeoutMs = 3000)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(
                stopwatch.ElapsedMilliseconds < timeoutMs,
                $"Timed out after {timeoutMs} ms waiting for condition.");
            PumpDispatcher();
            Thread.Sleep(20);
        }
    }

    private sealed class CountingFileStore : IAtomicFileStore
    {
        public int Writes { get; private set; }

        public string? LastContent { get; private set; }

        public void WriteText(string path, string content)
        {
            Writes++;
            LastContent = content;
            File.WriteAllText(path, content);
        }
    }

    private sealed class FakeWorkAreaProvider
    {
        private readonly MonitorWorkArea[] _areas;

        public FakeWorkAreaProvider(params MonitorWorkArea[] areas)
        {
            _areas = areas;
        }

        public int Calls { get; private set; }

        public IReadOnlyList<MonitorWorkArea> GetWorkAreas()
        {
            Calls++;
            return _areas;
        }
    }
}
