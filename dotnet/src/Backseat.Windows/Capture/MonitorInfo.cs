using System.Drawing;

namespace Backseat.Windows.Capture;

/// <summary>Physical-pixel bounds of one display monitor.</summary>
public sealed record MonitorInfo(int Left, int Top, int Right, int Bottom, bool IsPrimary)
{
    public int Width => Right - Left;

    public int Height => Bottom - Top;

    public Rectangle Bounds => new(Left, Top, Width, Height);

    public bool Contains(int x, int y)
    {
        return x >= Left && x < Right && y >= Top && y < Bottom;
    }
}

/// <summary>Physical-pixel work area (screen area excluding taskbar) of one display monitor.</summary>
public sealed record MonitorWorkArea(
    int Left,
    int Top,
    int Right,
    int Bottom,
    bool IsPrimary,
    double DpiScaleX = 1.0,
    double DpiScaleY = 1.0)
{
    public int Width => Right - Left;

    public int Height => Bottom - Top;
}
