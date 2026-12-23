// Decides where a window may go, in screen pixels. Only calculations, so they can be checked without real monitors.
namespace ClaudeSessionMonitor.Core;

// A rectangle on the desktop. All monitors share one coordinate system, so positions can be negative.
public readonly record struct Area(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

public static class Placement
{
    // How much of a window's title bar must be on a monitor for the user to be able to grab it.
    private const int TitleHeight = 30, GrabWidth = 100, GrabHeight = 20;

    // Returns the wanted place unchanged if the window can be reached there. Otherwise, for example when its monitor
    // was disconnected, returns the nearest place where the whole window is visible.
    // "monitors" holds the part of each monitor that is not taken by the taskbar.
    public static Area Fit(Area wanted, IReadOnlyList<Area> monitors)
    {
        foreach (var m in monitors)
            if (Overlap(wanted.Left, wanted.Right, m.Left, m.Right) >= GrabWidth
                && Overlap(wanted.Top, wanted.Top + TitleHeight, m.Top, m.Bottom) >= GrabHeight)
                return wanted;
        if (monitors.Count == 0) return wanted;

        var near = Nearest(wanted.Left + wanted.Width / 2, wanted.Top + wanted.Height / 2, monitors);
        int width = Math.Min(wanted.Width, near.Width), height = Math.Min(wanted.Height, near.Height);
        int left = Math.Clamp(wanted.Left, near.Left, near.Right - width), top = Math.Clamp(wanted.Top, near.Top, near.Bottom - height);
        return new(left, top, left + width, top + height);
    }

    // Returns where the strip goes: at the top edge of the monitor that holds the wanted point, or of the nearest one,
    // moved sideways only as far as needed to be completely visible.
    public static (int Left, int Top) Strip(int left, int top, int width, IReadOnlyList<Area> monitors)
    {
        if (monitors.Count == 0) return (left, top);
        var m = Nearest(left, top, monitors);
        return (Math.Max(m.Left, Math.Min(left, m.Right - width)), m.Top);
    }

    // Returns the monitor closest to a point.
    private static Area Nearest(int x, int y, IReadOnlyList<Area> monitors) => monitors.MinBy(m =>
    {
        // The distance is zero in the direction in which the point is already within the monitor.
        long dx = Math.Max(0, Math.Max(m.Left - x, x - (m.Right - 1))), dy = Math.Max(0, Math.Max(m.Top - y, y - (m.Bottom - 1)));
        return dx * dx + dy * dy;
    });

    // How many pixels two stretches have in common; negative if there is a gap between them.
    private static int Overlap(int from1, int to1, int from2, int to2) => Math.Min(to1, to2) - Math.Max(from1, from2);
}
