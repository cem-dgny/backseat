using System.Windows;
using Backseat.App.Services;
using Backseat.App.Views;
using Backseat.App.Views.Diagnostics;
using Xunit;

namespace Backseat.App.Tests.Infrastructure;

public sealed class TestWindowPlacementTests
{
    [Fact]
    public void TrySelectSecondaryMonitor_picks_non_primary_even_when_listed_first()
    {
        DisplayMonitorInfo[] monitors =
        [
            new(new RectInt32(3840, 458, 6400, 1898), IsPrimary: false, DpiScaleX: 1.0, DpiScaleY: 1.0),
            new(new RectInt32(0, 0, 3840, 2160), IsPrimary: true, DpiScaleX: 1.5, DpiScaleY: 1.5),
        ];

        bool found = TestWindowPlacement.TrySelectSecondaryMonitor(monitors, out DisplayMonitorInfo secondary);

        Assert.True(found);
        Assert.False(secondary.IsPrimary);
        Assert.Equal(new RectInt32(3840, 458, 6400, 1898), secondary.WorkAreaPixels);
    }

    [Fact]
    public void TrySelectSecondaryMonitor_picks_non_primary_when_listed_after_primary()
    {
        DisplayMonitorInfo[] monitors =
        [
            new(new RectInt32(0, 0, 1920, 1040), IsPrimary: true, DpiScaleX: 1.0, DpiScaleY: 1.0),
            new(new RectInt32(-2560, 0, 0, 1400), IsPrimary: false, DpiScaleX: 1.25, DpiScaleY: 1.25),
        ];

        bool found = TestWindowPlacement.TrySelectSecondaryMonitor(monitors, out DisplayMonitorInfo secondary);

        Assert.True(found);
        Assert.Equal(new RectInt32(-2560, 0, 0, 1400), secondary.WorkAreaPixels);
        Assert.Equal(1.25, secondary.DpiScaleX);
    }

    [Fact]
    public void TrySelectSecondaryMonitor_returns_false_for_single_monitor_ci_setup()
    {
        DisplayMonitorInfo[] monitors =
        [
            new(new RectInt32(0, 0, 1024, 728), IsPrimary: true, DpiScaleX: 1.0, DpiScaleY: 1.0),
        ];

        bool found = TestWindowPlacement.TrySelectSecondaryMonitor(monitors, out DisplayMonitorInfo secondary);

        Assert.False(found);
        Assert.Equal(default, secondary);
    }

    [Fact]
    public void TrySelectSecondaryMonitor_skips_zero_sized_monitors()
    {
        DisplayMonitorInfo[] monitors =
        [
            new(new RectInt32(1920, 0, 1920, 1080), IsPrimary: false),
            new(new RectInt32(0, 0, 1920, 1080), IsPrimary: true),
            new(new RectInt32(1920, 0, 4480, 1440), IsPrimary: false),
        ];

        bool found = TestWindowPlacement.TrySelectSecondaryMonitor(monitors, out DisplayMonitorInfo secondary);

        Assert.True(found);
        Assert.Equal(new RectInt32(1920, 0, 4480, 1440), secondary.WorkAreaPixels);
    }

    [Fact]
    public void ComputeTargetOriginPixels_insets_inside_secondary_work_area()
    {
        var workArea = new RectInt32(3840, 458, 6400, 1898);

        PointInt32 origin = TestWindowPlacement.ComputeTargetOriginPixels(workArea, 1280, 800);

        Assert.Equal(new PointInt32(3880, 498), origin);
        Assert.True(workArea.Contains(origin.X, origin.Y));
    }

    [Fact]
    public void ComputeTargetOriginPixels_clamps_inset_when_window_matches_or_exceeds_work_area()
    {
        var workArea = new RectInt32(1920, 100, 2944, 868);

        PointInt32 exact = TestWindowPlacement.ComputeTargetOriginPixels(workArea, 1024, 768);
        PointInt32 oversized = TestWindowPlacement.ComputeTargetOriginPixels(workArea, 1280, 900);
        PointInt32 tight = TestWindowPlacement.ComputeTargetOriginPixels(workArea, 1004, 748);

        Assert.Equal(new PointInt32(1920, 100), exact);
        Assert.Equal(new PointInt32(1920, 100), oversized);
        Assert.Equal(new PointInt32(1930, 110), tight);
    }

    [Fact]
    public void ComputeInitialDipOrigin_scales_by_primary_dpi_with_safe_fallback()
    {
        var target = new PointInt32(3880, 498);

        (double left, double top) = TestWindowPlacement.ComputeInitialDipOrigin(target, 1.5, 1.5);
        (double fallbackLeft, double fallbackTop) = TestWindowPlacement.ComputeInitialDipOrigin(target, 0.0, double.NaN);

        Assert.Equal(3880.0 / 1.5, left, 3);
        Assert.Equal(498.0 / 1.5, top, 3);
        Assert.Equal(3880.0, fallbackLeft, 3);
        Assert.Equal(498.0, fallbackTop, 3);
    }

    [Fact]
    public void PositionOnSecondaryMonitor_routes_shown_window_to_non_primary_monitor_when_attached()
    {
        StaTestApplication.RunOnSta(() =>
        {
            IReadOnlyList<DisplayMonitorInfo> monitors = TestWindowPlacement.EnumerateMonitors();
            bool hasSecondary = TestWindowPlacement.TryGetSecondaryWorkAreaPixels(out RectInt32 secondaryWorkArea);

            Assert.Equal(monitors.Count > 1 && monitors.Any(m => !m.IsPrimary), hasSecondary);

            var window = new Window
            {
                Width = 640,
                Height = 480,
            };
            TestWindowPlacement.PositionOnSecondaryMonitor(window);
            try
            {
                Assert.Equal(WindowStartupLocation.Manual, window.WindowStartupLocation);
                Assert.False(window.ShowInTaskbar);
                Assert.False(window.ShowActivated);

                window.Show();
                window.UpdateLayout();

                Assert.Equal(640.0, window.ActualWidth, 1.0);
                Assert.Equal(480.0, window.ActualHeight, 1.0);

                if (hasSecondary)
                {
                    Assert.True(
                        TestWindowPlacement.IsWindowOnNonPrimaryMonitor(window),
                        $"Expected shown window to reside on a non-primary monitor ({secondaryWorkArea}), "
                        + "but MonitorFromWindow resolved to primary.");
                    Assert.True(TestWindowPlacement.TryGetWindowMonitorInfo(window, out DisplayMonitorInfo host));
                    Assert.False(host.IsPrimary);
                    Assert.Equal(secondaryWorkArea, host.WorkAreaPixels);
                }
                else
                {
                    Assert.Equal(TestWindowPlacement.OffscreenFallbackCoordinate, window.Left);
                    Assert.Equal(TestWindowPlacement.OffscreenFallbackCoordinate, window.Top);
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void PositionOnSecondaryMonitor_routes_MainWindow_and_HotkeyDiagnosticsLauncher_off_primary()
    {
        StaTestApplication.RunOnSta(() =>
        {
            bool hasSecondary = TestWindowPlacement.TryGetSecondaryWorkAreaPixels(out _);

            var mainWindow = new MainWindow();
            TestWindowPlacement.PositionOnSecondaryMonitor(mainWindow);
            try
            {
                mainWindow.Show();
                mainWindow.UpdateLayout();

                Assert.False(mainWindow.ShowInTaskbar);
                Assert.False(mainWindow.ShowActivated);
                if (hasSecondary)
                {
                    Assert.True(TestWindowPlacement.IsWindowOnNonPrimaryMonitor(mainWindow));
                }
            }
            finally
            {
                mainWindow.Close();
            }

            var launcher = new HotkeyDiagnosticsLauncher
            {
                ConfigureWindow = window => TestWindowPlacement.PositionOnSecondaryMonitor(window),
            };
            HotkeyDiagnosticsWindow? diagnosticsWindow = null;
            HashSet<HotkeyDiagnosticsWindow> existing = Application.Current!.Windows
                .OfType<HotkeyDiagnosticsWindow>()
                .ToHashSet();
            try
            {
                launcher.Show();
                diagnosticsWindow = Application.Current.Windows
                    .OfType<HotkeyDiagnosticsWindow>()
                    .Single(candidate => !existing.Contains(candidate));

                Assert.False(diagnosticsWindow.ShowInTaskbar);
                Assert.False(diagnosticsWindow.ShowActivated);
                if (hasSecondary)
                {
                    Assert.True(TestWindowPlacement.IsWindowOnNonPrimaryMonitor(diagnosticsWindow));
                }
            }
            finally
            {
                launcher.Dispose();
                diagnosticsWindow?.Close();
            }
        });
    }
}
