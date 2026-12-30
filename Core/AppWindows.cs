// The windows a user can switch to, and which process each belongs to. Used to bring a program's window to the front
// when its name is clicked in the process list.
using System.Runtime.InteropServices;

namespace VitalSignsStrip.Core;

// One window: Windows' handle for it, the process it belongs to, and its title.
public sealed record AppWindow(IntPtr Handle, long ProcessId, string Title);

public static class AppWindows
{
    // Lists the windows that Alt+Tab would offer, the one used last first.
    public static List<AppWindow> List()
    {
        var windows = new List<AppWindow>();
        // Windows calls this once for each window.
        EnumWindows((window, _) =>
        {
            if (!IsVisible(window)) return true;
            var letters = new char[256];
            string title = new(letters, 0, GetWindowText(window, letters, letters.Length));
            if (title.Length == 0) return true;
            // Small tool windows, and windows that belong to another one (such as a dialog), are not listed separately
            // unless they ask for a place on the taskbar.
            const int extraStyles = -20, owner = 4;
            const long toolWindow = 0x80, onTaskbar = 0x40000;
            long style = GetWindowLongPtr(window, extraStyles);
            if ((style & onTaskbar) == 0 && ((style & toolWindow) != 0 || GetWindow(window, owner) != IntPtr.Zero)) return true;
            // "Ghost" is the stand-in Windows lays over a frozen window. "CoreWindow" ones are hidden parts of Store apps.
            string kind = ClassOf(window);
            if (kind is "Ghost" or "Windows.UI.Core.CoreWindow" or "Progman") return true;
            _ = GetWindowThreadProcessId(window, out int id);
            // The frame of a Store app belongs to a part of Windows; the app itself has a window inside that frame.
            // While the app is minimized, its window is outside the frame and has the same title.
            if (kind == "ApplicationFrameWindow")
            {
                const string inner = "Windows.UI.Core.CoreWindow";
                IntPtr inside = FindWindowEx(window, IntPtr.Zero, inner, null);
                if (inside == IntPtr.Zero) inside = FindWindowEx(IntPtr.Zero, IntPtr.Zero, inner, title);
                if (inside != IntPtr.Zero) _ = GetWindowThreadProcessId(inside, out id);
            }
            windows.Add(new(window, id, title));
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    // Shown, and not "cloaked" (there, but not drawn). Windows cloaks those on another virtual desktop with value 2, and
    // these are wanted: bringing one forward switches to that desktop. It uses the same value for closed Store apps that it
    // keeps asleep, so such a window only counts if it really belongs to another desktop.
    private static bool IsVisible(IntPtr window)
    {
        if (!IsWindowVisible(window)) return false;
        if (DwmGetWindowAttribute(window, 14 /* cloaked */, out int cloaked, sizeof(int)) != 0 || cloaked == 0) return true;
        return cloaked == 2 && OnAnotherDesktop(window);
    }

    // Windows' own service that knows which virtual desktop a window is on.
    private static readonly Lazy<IVirtualDesktopManager?> Desktops = new(() =>
    {
        try { return (IVirtualDesktopManager?)Activator.CreateInstance(Type.GetTypeFromCLSID(new("aa509086-5ca9-4c25-8f95-589d3c07b48a"))!); }
        // Not available; then windows on other desktops are simply not listed.
        catch (Exception e) when (e is COMException or InvalidCastException) { return null; }
    });

    // Whether a window is on another virtual desktop of Windows than the one in view.
    private static bool OnAnotherDesktop(IntPtr window) =>
        Desktops.Value is { } desktops
        && desktops.GetWindowDesktopId(window, out Guid desktop) == 0 && desktop != Guid.Empty
        && desktops.IsWindowOnCurrentVirtualDesktop(window, out bool here) == 0 && !here;

    // The part of that service used here, in the order Windows defines.
    [ComImport, Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr window, [MarshalAs(UnmanagedType.Bool)] out bool here);
        [PreserveSig] int GetWindowDesktopId(IntPtr window, out Guid desktop);
    }

    // Restores a minimized window and puts it in front. If a dialog of that window is open, the dialog gets the keyboard.
    // The requests are only posted to the window, so a frozen program cannot freeze this app.
    public static void BringForward(IntPtr window)
    {
        if (IsIconic(window)) ShowWindowAsync(window, 9 /* restore */);
        IntPtr dialog = GetLastActivePopup(window);
        SetForegroundWindow(dialog != IntPtr.Zero && IsWindowVisible(dialog) ? dialog : window);
    }

    // Whether the window is still minimized, which after BringForward means that Windows did not allow restoring it.
    public static bool IsMinimized(IntPtr window) => IsIconic(window);

    // The kind of a window, as its program registered it with Windows.
    private static string ClassOf(IntPtr window)
    {
        var name = new char[64];
        return new string(name, 0, GetClassName(window, name, name.Length));
    }

    private delegate bool WindowFound(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowFound found, IntPtr data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, int which);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern long GetWindowLongPtr(IntPtr window, int which);
    [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, [Out] char[] text, int room);
    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, [Out] char[] name, int room);
    [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? title);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetLastActivePopup(IntPtr window);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
}
