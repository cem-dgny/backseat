using Backseat.Core.State;
using Xunit;

namespace Backseat.Core.Tests.State;

public sealed class WindowPlacementClamperTests
{
    private static readonly WorkArea Primary1920 = new(0, 0, 1920, 1040, true);

    [Fact]
    public void Visible_window_inside_work_area_is_unchanged()
    {
        var saved = new WindowRect(100, 80, 1280, 800);

        WindowRect result = WindowPlacementClamper.Clamp(saved, [Primary1920]);

        Assert.Equal(saved, result);
    }

    [Fact]
    public void Partially_visible_window_meeting_threshold_is_pulled_into_matched_monitor()
    {
        WindowRect leftResult = WindowPlacementClamper.Clamp(
            new WindowRect(-500, 100, 1280, 800),
            [Primary1920]);
        Assert.Equal(new WindowRect(0, 100, 1280, 800), leftResult);

        WindowRect rightResult = WindowPlacementClamper.Clamp(
            new WindowRect(1800, 900, 1280, 800),
            [Primary1920]);
        Assert.Equal(new WindowRect(640, 240, 1280, 800), rightResult);
    }

    [Fact]
    public void Exactly_minimum_visible_intersection_qualifies()
    {
        WindowRect result = WindowPlacementClamper.Clamp(
            new WindowRect(-1820, 980, 1920, 60),
            [Primary1920],
            minWidth: 1,
            minHeight: 1);

        Assert.Equal(new WindowRect(0, 980, 1920, 60), result);
    }

    [Fact]
    public void Below_minimum_visible_intersection_centers_on_primary()
    {
        WindowRect tooNarrow = WindowPlacementClamper.Clamp(
            new WindowRect(-1900, 0, 1980, 600),
            [Primary1920],
            minWidth: 1,
            minHeight: 1);
        Assert.Equal(new WindowRect(0, 220, 1920, 600), tooNarrow);

        WindowRect tooShort = WindowPlacementClamper.Clamp(
            new WindowRect(0, -900, 800, 950),
            [Primary1920],
            minWidth: 1,
            minHeight: 1);
        Assert.Equal(new WindowRect(560, 45, 800, 950), tooShort);
    }

    [Fact]
    public void Multi_monitor_selection_prefers_largest_intersection()
    {
        WorkArea left = new(-1920, 0, 0, 1080, false);
        WorkArea right = new(0, 0, 1920, 1080, true);

        WindowRect result = WindowPlacementClamper.Clamp(
            new WindowRect(-900, 100, 1200, 800),
            [left, right]);

        Assert.Equal(new WindowRect(-1200, 100, 1200, 800), result);
    }

    [Fact]
    public void Multi_monitor_tie_keeps_earlier_listed_monitor()
    {
        WorkArea first = new(-1920, 0, 0, 1080, false);
        WorkArea second = new(0, 0, 1920, 1080, true);

        WindowRect result = WindowPlacementClamper.Clamp(
            new WindowRect(-600, 0, 1200, 800),
            [first, second]);

        Assert.Equal(new WindowRect(-1200, 0, 1200, 800), result);
    }

    [Fact]
    public void Size_is_clamped_to_work_area_and_minimum_size()
    {
        WindowRect oversized = WindowPlacementClamper.Clamp(
            new WindowRect(0, 0, 3000, 2000),
            [Primary1920]);
        Assert.Equal(new WindowRect(0, 0, 1920, 1040), oversized);

        WindowRect tooSmall = WindowPlacementClamper.Clamp(
            new WindowRect(100, 100, 300, 200),
            [Primary1920]);
        Assert.Equal(new WindowRect(100, 100, 560, 560), tooSmall);

        WindowRect customMin = WindowPlacementClamper.Clamp(
            new WindowRect(100, 100, 200, 200),
            [Primary1920],
            minWidth: 400,
            minHeight: 300);
        Assert.Equal(new WindowRect(100, 100, 400, 300), customMin);
    }

    [Fact]
    public void Missing_saved_size_centers_default_size_on_primary()
    {
        WindowRect zero = WindowPlacementClamper.Clamp(
            new WindowRect(9999, 9999, 0, 0),
            [Primary1920]);
        Assert.Equal(new WindowRect(320, 120, 1280, 800), zero);

        WindowRect negative = WindowPlacementClamper.Clamp(
            new WindowRect(-50, -50, -10, -10),
            [Primary1920]);
        Assert.Equal(new WindowRect(320, 120, 1280, 800), negative);
    }

    [Fact]
    public void Default_size_clamps_to_work_area_and_never_starts_negative()
    {
        WindowRect medium = WindowPlacementClamper.Clamp(
            new WindowRect(0, 0, 0, 0),
            [new WorkArea(0, 0, 1024, 768, true)]);
        Assert.Equal(new WindowRect(0, 0, 1024, 768), medium);

        WindowRect tiny = WindowPlacementClamper.Clamp(
            new WindowRect(0, 0, 0, 0),
            [new WorkArea(0, 0, 400, 300, true)]);
        Assert.Equal(new WindowRect(0, 0, 560, 560), tiny);
        Assert.True(tiny.Width > 0 && tiny.Height > 0);
        Assert.True(tiny.Left >= 0 && tiny.Top >= 0);
    }

    [Fact]
    public void Primary_selection_uses_flag_then_point_zero_then_first_area()
    {
        WorkArea left = new(-1920, 0, 0, 1080, false);
        WorkArea right = new(0, 0, 1920, 1080, false);
        WindowRect containingZero = WindowPlacementClamper.Clamp(
            new WindowRect(0, 0, 0, 0),
            [left, right]);
        Assert.Equal(new WindowRect(320, 140, 1280, 800), containingZero);

        WorkArea offOriginA = new(100, 100, 1100, 700, false);
        WorkArea offOriginB = new(2000, 0, 3000, 700, false);
        WindowRect firstFallback = WindowPlacementClamper.Clamp(
            new WindowRect(0, 0, 0, 0),
            [offOriginA, offOriginB]);
        Assert.Equal(new WindowRect(100, 100, 1000, 600), firstFallback);

        WorkArea flaggedPrimary = new(2000, 0, 3000, 800, true);
        WorkArea unflagging = new(0, 0, 1920, 1080, false);
        WindowRect explicitPrimary = WindowPlacementClamper.Clamp(
            new WindowRect(0, 0, 0, 0),
            [unflagging, flaggedPrimary]);
        Assert.Equal(new WindowRect(2000, 0, 1000, 800), explicitPrimary);
    }

    [Fact]
    public void Empty_monitor_list_uses_synthetic_primary_area()
    {
        WindowRect invalidSaved = WindowPlacementClamper.Clamp(
            new WindowRect(0, 0, 0, 0),
            []);
        Assert.Equal(new WindowRect(0, 0, 1280, 800), invalidSaved);

        WindowRect offscreen = WindowPlacementClamper.Clamp(
            new WindowRect(5000, 5000, 1000, 600),
            []);
        Assert.Equal(new WindowRect(140, 100, 1000, 600), offscreen);
    }

    [Fact]
    public void Invalid_work_areas_are_filtered_out()
    {
        WorkArea empty = new(0, 0, 0, 0, true);
        WorkArea valid = new(10, 20, 1010, 620, false);

        WindowRect result = WindowPlacementClamper.Clamp(
            new WindowRect(0, 0, 0, 0),
            [empty, valid]);

        Assert.Equal(new WindowRect(10, 20, 1000, 600), result);
    }

    [Fact]
    public void Clamp_is_pure_and_deterministic()
    {
        var saved = new WindowRect(-500, 100, 1280, 800);
        WorkArea[] monitors = [Primary1920];

        WindowRect first = WindowPlacementClamper.Clamp(saved, monitors);
        WindowRect second = WindowPlacementClamper.Clamp(saved, monitors);

        Assert.Equal(first, second);
        Assert.Equal(new WindowRect(-500, 100, 1280, 800), saved);
        Assert.Equal(new WorkArea(0, 0, 1920, 1040, true), Primary1920);
    }
}
