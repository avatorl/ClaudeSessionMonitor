// Asks Windows where windows and monitors are, and moves windows. Everything is in real screen pixels, because WPF's own
// units are unreliable when the monitors use different scaling.
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using ClaudeSessionMonitor.Core;
using Forms = System.Windows.Forms;

namespace ClaudeSessionMonitor;

public static class Desktop
{
    // The usable part of every monitor, without the taskbar.
    public static List<Area> Monitors() => Forms.Screen.AllScreens.Select(s => ToArea(s.WorkingArea)).ToList();

    // Where the window is now.
    public static Area PlaceOf(Window window)
    {
        GetWindowRect(HandleOf(window), out var place);
        return place;
    }

    // Where a maximized or minimized window goes back to, and whether it is, or will again be, maximized.
    public static (Area Place, bool Maximized) NormalPlaceOf(Window window)
    {
        var answer = new WindowPlacement { Size = Marshal.SizeOf<WindowPlacement>() };
        GetWindowPlacement(HandleOf(window), ref answer);
        const int showsMaximized = 3, restoresToMaximized = 2;
        return (answer.Normal, answer.State == showsMaximized || (answer.Flags & restoresToMaximized) != 0);
    }

    // Moves a window, and also gives it this size unless keepSize is set. Doesn't activate it or bring it to the front.
    public static void Move(Window window, Area place, bool keepSize = false)
    {
        const uint noSize = 0x0001, noReorder = 0x0004, noActivate = 0x0010;
        uint how = noReorder | noActivate | (keepSize ? noSize : 0);
        IntPtr handle = HandleOf(window);
        SetWindowPos(handle, IntPtr.Zero, place.Left, place.Top, place.Width, place.Height, how);
        // When a window arrives on a monitor with other scaling, WPF resizes it. The second time it is already there and
        // gets exactly the size asked for.
        if (!keepSize && PlaceOf(window) != place) SetWindowPos(handle, IntPtr.Zero, place.Left, place.Top, place.Width, place.Height, how);
    }

    // How much larger than normal everything is on the monitor at this point (or the closest one), such as 1.5 for 150%.
    public static double ScaleAt(int left, int top) =>
        GetDpiForMonitor(MonitorFromPoint(new(left, top), 2 /* nearest */), 0, out int dpi, out _) == 0 ? dpi / 96.0 : 1;

    // Windows' own number for the window. It is created first if the window has never been shown.
    private static IntPtr HandleOf(Window window) => new WindowInteropHelper(window).EnsureHandle();

    // Translates a rectangle from Windows Forms into the app's own kind.
    private static Area ToArea(System.Drawing.Rectangle r) => new(r.Left, r.Top, r.Right, r.Bottom);

    // Declarations of the Windows functions used above.
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPlacement
    {
        public int Size, Flags, State, MinimizedX, MinimizedY, MaximizedX, MaximizedY;
        public Area Normal;
    }
    private record struct ScreenPoint(int X, int Y);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(ScreenPoint point, int how);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int kind, out int x, out int y);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Area rect);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr window, ref WindowPlacement placement);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
