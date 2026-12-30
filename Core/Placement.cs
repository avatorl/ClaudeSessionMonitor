// Decides where a window may go, in screen pixels. Only calculations, so they can be checked without real monitors.
namespace VitalSignsStrip.Core;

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

        var near = MonitorOf(wanted, monitors);
        int width = Math.Min(wanted.Width, near.Width), height = Math.Min(wanted.Height, near.Height);
        int left = Math.Clamp(wanted.Left, near.Left, near.Right - width), top = Math.Clamp(wanted.Top, near.Top, near.Bottom - height);
        return new(left, top, left + width, top + height);
    }

    // Returns the monitor that holds the middle of a window, or the nearest one.
    public static Area MonitorOf(Area window, IReadOnlyList<Area> monitors) =>
        Nearest(window.Left + window.Width / 2, window.Top + window.Height / 2, monitors);

    // Returns the window's place once it is this wide, but never wider than its monitor. It grows to the right, and moves to
    // the left only as far as needed to stay on the monitor.
    public static Area Widen(Area window, int width, IReadOnlyList<Area> monitors)
    {
        if (monitors.Count == 0) return window with { Right = window.Left + width };
        var monitor = MonitorOf(window, monitors);
        width = Math.Min(width, monitor.Width);
        int left = Math.Min(window.Left, monitor.Right - width);
        return window with { Left = left, Right = left + width };
    }

    // Returns where the strip goes: at the top edge of the monitor that holds the wanted point, or of the nearest one,
    // moved sideways only as far as needed to be completely visible, with "gap" pixels between it and the edges.
    public static (int Left, int Top) Strip(int left, int top, int width, IReadOnlyList<Area> monitors, int gap)
    {
        if (monitors.Count == 0) return (left, top);
        var m = Nearest(left, top, monitors);
        return (Math.Max(m.Left + gap, Math.Min(left, m.Right - gap - width)), m.Top);
    }

    // Returns the strip's place and width while the user drags one of its edges "moved" pixels to the right (negative: to the
    // left). The opposite edge stays where it is. The strip stays on its monitor and never gets narrower than "smallest".
    public static (int Left, int Width) Resize(Area start, int moved, bool leftEdge, int smallest, Area monitor, int gap)
    {
        int room = leftEdge ? start.Right - monitor.Left - gap : monitor.Right - gap - start.Left;
        int width = Math.Max(smallest, Math.Min(start.Width + (leftEdge ? -moved : moved), room));
        return (leftEdge ? start.Right - width : start.Left, width);
    }

    // Puts two strips on one monitor next to each other, "gap" pixels apart. "first" is the one that wants to be further left. If they would
    // overlap, the second moves to the right; if there is no room, the first moves to the left. Both apps calculate this from
    // the same numbers, so they always agree. Only if both together are wider than the monitor do they still overlap.
    public static (int First, int Second) SideBySide((int Left, int Width) first, (int Left, int Width) second, Area monitor, int gap)
    {
        int right = Math.Max(second.Left, first.Left + first.Width + gap);
        right = Math.Min(right, monitor.Right - gap - second.Width);
        int left = Math.Min(first.Left, right - gap - first.Width);
        return (Math.Max(monitor.Left + gap, left), right);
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
