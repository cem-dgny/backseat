using Backseat.Core.Contracts;
using Backseat.Windows.Capture;
using Xunit;

namespace Backseat.Windows.Tests.Capture;

public sealed class MonitorLocatorTests
{
    private static readonly MonitorInfo SecondaryLeft = new(-2560, -360, 0, 1080, false);
    private static readonly MonitorInfo SecondaryRight = new(3840, 0, 6400, 1440, false);
    private static readonly MonitorInfo PrimaryFlagged = new(0, 0, 3840, 2160, true);

    [Fact]
    public void SelectPrimary_prefers_primary_flag_even_when_primary_is_index_2()
    {
        MonitorInfo[] monitors = [SecondaryLeft, SecondaryRight, PrimaryFlagged];

        MonitorInfo? selected = MonitorLocator.SelectPrimary(monitors);

        Assert.Same(PrimaryFlagged, selected);
        Assert.Equal(2, Array.IndexOf(monitors, selected));
    }

    [Fact]
    public void SelectPrimary_falls_back_to_monitor_containing_origin_not_index_1()
    {
        MonitorInfo left = new(-1280, 0, 0, 720, false);
        MonitorInfo origin = new(0, 0, 1920, 1080, false);
        MonitorInfo right = new(1920, 0, 3200, 720, false);
        MonitorInfo[] monitors = [left, right, origin];

        Assert.Same(origin, MonitorLocator.SelectPrimary(monitors));
    }

    [Fact]
    public void SelectPrimary_falls_back_to_first_monitor_then_null_when_empty()
    {
        MonitorInfo first = new(-1280, 0, -640, 360, false);
        MonitorInfo second = new(-640, 0, 0, 360, false);

        Assert.Same(first, MonitorLocator.SelectPrimary([first, second]));
        Assert.Null(MonitorLocator.SelectPrimary([]));
    }

    [Fact]
    public void SelectMonitor_resolves_primary_active_and_one_based_index()
    {
        MonitorInfo[] monitors = [SecondaryLeft, PrimaryFlagged, SecondaryRight];
        MonitorInfo active = SecondaryRight;

        Assert.Same(PrimaryFlagged, MonitorLocator.SelectMonitor("primary", monitors, active));
        Assert.Same(active, MonitorLocator.SelectMonitor("active", monitors, active));
        Assert.Same(SecondaryLeft, MonitorLocator.SelectMonitor("1", monitors, active));
        Assert.Same(PrimaryFlagged, MonitorLocator.SelectMonitor("2", monitors, active));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("4")]
    [InlineData("99")]
    [InlineData("bogus")]
    public void SelectMonitor_invalid_or_out_of_range_falls_back_to_primary(string? mode)
    {
        MonitorInfo[] monitors = [SecondaryLeft, SecondaryRight, PrimaryFlagged];

        MonitorInfo? selected = MonitorLocator.SelectMonitor(mode, monitors, activeMonitor: null);

        Assert.Same(PrimaryFlagged, selected);
    }

    [Fact]
    public void Instance_active_mode_uses_injected_active_and_falls_back_to_primary()
    {
        MonitorInfo[] monitors = [SecondaryLeft, SecondaryRight, PrimaryFlagged];
        MonitorInfo? active = SecondaryRight;
        var locator = new MonitorLocator(() => monitors, () => active);

        Assert.Same(SecondaryRight, locator.SelectMonitor("active"));

        active = null;
        Assert.Same(PrimaryFlagged, locator.SelectMonitor("active"));
    }

    [Fact]
    public void Instance_index_mode_is_one_based_and_out_of_range_uses_primary()
    {
        MonitorInfo[] monitors = [SecondaryLeft, SecondaryRight, PrimaryFlagged];
        var locator = new MonitorLocator(() => monitors, () => null);

        Assert.Same(PrimaryFlagged, locator.SelectMonitor("3"));
        Assert.Same(PrimaryFlagged, locator.SelectMonitor("4"));
        Assert.Same(PrimaryFlagged, locator.SelectMonitor("primary"));
    }

    [Fact]
    public void Instance_primary_matches_queried_primary_bounds_when_flag_missing()
    {
        MonitorInfo left = new(-1280, 0, 0, 720, false);
        MonitorInfo queriedMatch = new(0, 0, 1920, 1080, false);
        MonitorInfo right = new(1920, 0, 3200, 720, false);
        MonitorInfo[] monitors = [left, right, queriedMatch];
        var locator = new MonitorLocator(() => monitors, () => null, () => new MonitorInfo(0, 0, 1920, 1080, true));

        MonitorInfo? selected = locator.GetPrimaryMonitor();

        Assert.Same(queriedMatch, selected);
    }

    [Fact]
    public void GetPrimaryMonitor_never_throws_when_probes_throw()
    {
        var locator = new MonitorLocator(
            () => throw new InvalidOperationException("enum failed"),
            () => throw new InvalidOperationException("active failed"));

        Assert.Empty(locator.EnumerateMonitors());
        Assert.Null(locator.GetActiveMonitor());
        Assert.Null(locator.GetPrimaryMonitor());
    }

    [Fact]
    public void SelectForConfig_uses_active_only_when_configured_and_available()
    {
        MonitorInfo[] monitors = [SecondaryLeft, SecondaryRight, PrimaryFlagged];
        var locator = new MonitorLocator(() => monitors, () => SecondaryLeft);

        Assert.Same(
            SecondaryLeft,
            locator.SelectForConfig(new ScreenConfig { CaptureActiveMonitor = true }));
        Assert.Same(
            PrimaryFlagged,
            locator.SelectForConfig(new ScreenConfig { CaptureActiveMonitor = false }));
    }

    [Fact]
    public void SelectForConfig_active_unavailable_falls_back_to_primary_at_index_2()
    {
        MonitorInfo[] monitors = [SecondaryLeft, SecondaryRight, PrimaryFlagged];
        var locator = new MonitorLocator(() => monitors, () => null);

        MonitorInfo? selected = locator.SelectForConfig(new ScreenConfig { CaptureActiveMonitor = true });

        Assert.Same(PrimaryFlagged, selected);
    }

    [Fact]
    public void ListWorkAreas_uses_injected_provider_and_preserves_order_and_fields()
    {
        MonitorWorkArea primary = new(0, 0, 1920, 1040, true);
        MonitorWorkArea secondary = new(-2560, 40, -400, 1440, false);
        var locator = new MonitorLocator(
            () => [],
            () => null,
            () => null,
            () => [primary, secondary]);

        IReadOnlyList<MonitorWorkArea> areas = locator.ListWorkAreas();

        Assert.Equal([primary, secondary], areas);
        Assert.Equal(1920, areas[0].Width);
        Assert.Equal(1040, areas[0].Height);
        Assert.True(areas[0].IsPrimary);
        Assert.Equal(2160, areas[1].Width);
        Assert.Equal(1400, areas[1].Height);
        Assert.False(areas[1].IsPrimary);
    }

    [Fact]
    public void ListWorkAreas_returns_empty_when_provider_throws_or_returns_null()
    {
        var throwing = new MonitorLocator(
            () => [],
            () => null,
            null,
            () => throw new InvalidOperationException("enum work areas failed"));
        var returningNull = new MonitorLocator(
            () => [],
            () => null,
            null,
            () => null!);

        Assert.Empty(throwing.ListWorkAreas());
        Assert.Empty(returningNull.ListWorkAreas());
    }

    [Fact]
    public void ListWorkAreas_carries_per_monitor_dpi_scale_and_defaults_to_one()
    {
        MonitorWorkArea primary = new(0, 0, 1920, 1080, true, 1.0, 1.0);
        MonitorWorkArea secondary = new(1920, 0, 3840, 2160, false, 1.5, 1.5);
        var locator = new MonitorLocator(
            () => [],
            () => null,
            null,
            () => [primary, secondary]);

        IReadOnlyList<MonitorWorkArea> areas = locator.ListWorkAreas();

        Assert.Equal(2, areas.Count);
        Assert.Equal(1.0, areas[0].DpiScaleX);
        Assert.Equal(1.0, areas[0].DpiScaleY);
        Assert.Equal(1.5, areas[1].DpiScaleX);
        Assert.Equal(1.5, areas[1].DpiScaleY);

        var legacy = new MonitorWorkArea(0, 0, 100, 100, true);
        Assert.Equal(1.0, legacy.DpiScaleX);
        Assert.Equal(1.0, legacy.DpiScaleY);
    }

    [Fact]
    public void Four_argument_constructor_keeps_monitor_selection_behavior()
    {
        MonitorInfo[] monitors = [SecondaryLeft, SecondaryRight, PrimaryFlagged];
        var locator = new MonitorLocator(
            () => monitors,
            () => SecondaryRight,
            () => null,
            () => [new MonitorWorkArea(0, 0, 1920, 1040, true)]);

        Assert.Equal(monitors, locator.EnumerateMonitors());
        Assert.Same(SecondaryRight, locator.GetActiveMonitor());
        Assert.Same(PrimaryFlagged, locator.SelectMonitor("primary"));
        Assert.Single(locator.ListWorkAreas());
    }
}
