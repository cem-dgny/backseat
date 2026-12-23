namespace Backseat.Core.State;

public sealed record WindowRect(int Left, int Top, int Width, int Height);

public sealed record WorkArea(int Left, int Top, int Right, int Bottom, bool IsPrimary)
{
    public int Width => Right - Left;

    public int Height => Bottom - Top;
}

public static class WindowPlacementClamper
{
    public const int MinVisibleWidth = 100;
    public const int MinVisibleHeight = 60;
    public const int DefaultWidth = 1280;
    public const int DefaultHeight = 800;

    public static WindowRect Clamp(
        WindowRect saved,
        IReadOnlyList<WorkArea> monitors,
        int minWidth = 560,
        int minHeight = 560)
    {
        ArgumentNullException.ThrowIfNull(saved);

        int floorWidth = Math.Max(0, minWidth);
        int floorHeight = Math.Max(0, minHeight);

        var areas = new List<WorkArea>();
        if (monitors is not null)
        {
            foreach (WorkArea monitor in monitors)
            {
                if (monitor is not null && monitor.Width > 0 && monitor.Height > 0)
                {
                    areas.Add(monitor);
                }
            }
        }

        if (areas.Count == 0)
        {
            areas.Add(new WorkArea(
                0,
                0,
                Math.Max(DefaultWidth, floorWidth),
                Math.Max(DefaultHeight, floorHeight),
                true));
        }

        WorkArea primary = SelectPrimary(areas);

        if (saved.Width <= 0 || saved.Height <= 0)
        {
            int width = ClampSize(DefaultWidth, floorWidth, primary.Width);
            int height = ClampSize(DefaultHeight, floorHeight, primary.Height);
            return Centered(primary, width, height);
        }

        long savedRight = (long)saved.Left + saved.Width;
        long savedBottom = (long)saved.Top + saved.Height;

        WorkArea? matched = null;
        long bestIntersectionArea = -1;
        foreach (WorkArea area in areas)
        {
            long interWidth = Math.Max(
                0L,
                Math.Min(savedRight, area.Right) - Math.Max(saved.Left, area.Left));
            long interHeight = Math.Max(
                0L,
                Math.Min(savedBottom, area.Bottom) - Math.Max(saved.Top, area.Top));
            if (interWidth < MinVisibleWidth || interHeight < MinVisibleHeight)
            {
                continue;
            }

            long intersectionArea = interWidth * interHeight;
            if (intersectionArea > bestIntersectionArea)
            {
                bestIntersectionArea = intersectionArea;
                matched = area;
            }
        }

        WorkArea target = matched ?? primary;
        int clampedWidth = ClampSize(saved.Width, floorWidth, target.Width);
        int clampedHeight = ClampSize(saved.Height, floorHeight, target.Height);

        if (matched is null)
        {
            return Centered(target, clampedWidth, clampedHeight);
        }

        int maxLeft = Math.Max(target.Left, target.Right - clampedWidth);
        int maxTop = Math.Max(target.Top, target.Bottom - clampedHeight);
        int left = Math.Clamp(saved.Left, target.Left, maxLeft);
        int top = Math.Clamp(saved.Top, target.Top, maxTop);
        return new WindowRect(left, top, clampedWidth, clampedHeight);
    }

    private static WorkArea SelectPrimary(IReadOnlyList<WorkArea> areas)
    {
        foreach (WorkArea area in areas)
        {
            if (area.IsPrimary)
            {
                return area;
            }
        }

        foreach (WorkArea area in areas)
        {
            if (area.Left <= 0 && 0 < area.Right && area.Top <= 0 && 0 < area.Bottom)
            {
                return area;
            }
        }

        return areas[0];
    }

    private static int ClampSize(int desired, int minimum, int available)
    {
        int maximum = Math.Max(minimum, available);
        return Math.Clamp(desired, minimum, maximum);
    }

    private static WindowRect Centered(WorkArea area, int width, int height)
    {
        int left = area.Left + ((area.Width - width) / 2);
        int top = area.Top + ((area.Height - height) / 2);
        left = Math.Max(left, area.Left);
        top = Math.Max(top, area.Top);
        return new WindowRect(left, top, width, height);
    }
}
