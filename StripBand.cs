// Keeps a band at the top of a monitor free for the strip, the way the taskbar keeps its own space: maximized and new
// windows then start below it. Vital Signs Strip and Cr24 Media contain the same file. If both strips are on one
// monitor, only one of the apps reserves the band and both strips share it. Each app also works without the other.
//
// The apps find each other through a hidden window with a fixed title. Notes attached to that window say what each app wants
// and has: the monitor and height it wishes, the monitor it has reserved, and where strips stand in that band. They also say where the
// app's strip wants to be and how wide it is, so that the two strips never cover each other, with or without a band.
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using VitalSignsStrip.Core;

namespace VitalSignsStrip;

public sealed class StripBand : IDisposable
{
    // Both apps must use the same title, notes and message. Change them only together.
    private const string Title = "StripBand.v1";
    private const string WishMonitor = "WishMonitor", WishHeight = "WishHeight", OwnMonitor = "OwnMonitor", OwnTop = "OwnTop", StripHigh = "StripHigh";
    private const string StripMonitor = "StripMonitor", StripLeft = "StripLeft", StripWidth = "StripWidth";
    private static readonly int Changed = RegisterWindowMessage("StripBand.v1.Changed");
    // Windows sends this to all windows when the taskbar was restarted. All reservations are lost then.
    private static readonly int TaskbarRestarted = RegisterWindowMessage("TaskbarCreated");
    private const int BarMessage = 0x8001;
    // The free space beside a strip, and at least this much above and below it in a band, in WPF units.
    private const double Gap = 5;
    // The height of the band, in WPF units; chosen by the user. It is higher only for a strip that would not fit.
    private const double Height = 48;

    private readonly HwndSource _window;
    private readonly Action _moveStrip;
    private bool _registered, _waiting;
    private IntPtr _wishMonitor, _ownMonitor;
    private int _wishHeight, _stripHeight;
    // Where the strip is and how high it is, as last said. The monitor is looked up from this each time.
    private (int Left, int Top)? _strip;
    private double _height;
    private Area _reserved;

    // "moveStrip" is called when the band appeared, moved or disappeared, so that the strip can follow.
    public StripBand(Action moveStrip)
    {
        _moveStrip = moveStrip;
        // An ordinary top-level window that is never shown. "Tool window" keeps it out of Alt+Tab.
        const int popup = unchecked((int)0x80000000), toolWindow = 0x80, noActivate = 0x08000000;
        _window = new HwndSource(new HwndSourceParameters(Title) { WindowStyle = popup, ExtendedWindowStyle = toolWindow | noActivate, Width = 0, Height = 0 });
        _window.AddHook(OnMessage);
    }

    // Says where the strip is and how high it is, in WPF units. Without a place, no band is wanted.
    public void Want((int Left, int Top)? strip, double height)
    {
        if (_window.IsDisposed) return;
        (_strip, _height) = (strip, height);
        Arrange();
    }

    // Works out which monitor the band is wanted on and how high it must be. Windows gives a monitor a new number when it
    // comes back, for example after standby, so a number kept from earlier can point at nothing.
    private void FindWish()
    {
        _wishMonitor = IntPtr.Zero;
        _wishHeight = _stripHeight = 0;
        if (_strip is { } place)
        {
            _wishMonitor = MonitorFromPoint(new(place.Left, place.Top), 2 /* nearest */);
            double scale = ScaleOf(_wishMonitor);
            _stripHeight = (int)Math.Ceiling(_height * scale);
            _wishHeight = Math.Max((int)Math.Round(Height * scale), _stripHeight + 2 * GapOn(_wishMonitor));
        }
    }

    // How much larger than normal everything is on this monitor, such as 1.5 for 150%.
    private static double ScaleOf(IntPtr monitor) => GetDpiForMonitor(monitor, 0, out int dpi, out _) == 0 ? dpi / 96.0 : 1;

    // The free space around a strip in pixels, on this monitor or on the one closest to a point.
    private static int GapOn(IntPtr monitor) => (int)Math.Round(Gap * ScaleOf(monitor));
    public static int GapAt(int left, int top) => GapOn(MonitorFromPoint(new(left, top), 2 /* nearest */));

    // Says where this app's strip wants to be, and returns how far left it can really be without covering the other strip.
    // A hidden strip has the width 0 and is in nobody's way.
    public int MakeRoom(int left, int top, int width)
    {
        if (_window.IsDisposed) return left;
        IntPtr me = _window.Handle, monitor = MonitorFromPoint(new(left, top), 2 /* nearest */);
        var others = AllApps().Where(app => app != me).ToList();
        // The other strip may have to move now, or may move back.
        if (Note(StripMonitor, monitor) | Note(StripLeft, left) | Note(StripWidth, width))
            foreach (var app in others) PostMessage(app, Changed, 0, 0);

        if (width == 0) return left;
        foreach (var app in others)
        {
            var other = (Left: (int)GetProp(app, StripLeft), Width: (int)GetProp(app, StripWidth));
            if (other.Width == 0 || GetProp(app, StripMonitor) != monitor) continue;
            var area = InfoOf(monitor).Free;
            // If both want the same place, the lower window number goes first, so that both apps decide alike.
            return (left, me).CompareTo((other.Left, app)) < 0
                ? Placement.SideBySide((left, width), other, area, GapOn(monitor)).First
                : Placement.SideBySide(other, (left, width), area, GapOn(monitor)).Second;
        }
        return left;
    }

    // The part of a monitor in which a strip can stand. The band belongs to it, unlike in Windows' own numbers. It is the
    // monitor that contains this point, or the closest one. Windows decides that from whole monitors: a place at the very top
    // of one is outside the part for the strip, and could otherwise seem closer to the monitor beside it.
    public static Area AreaAt(int left, int top) => AreaOf(MonitorFromPoint(new(left, top), 2 /* nearest */));

    // The same for the monitor that shows most of this window.
    public static Area AreaOf(System.Windows.Window window) => AreaOf(MonitorFromWindow(new WindowInteropHelper(window).EnsureHandle(), 2));

    // The work of the two above: the free part as Windows says, and the band on top of it if one of the apps keeps one there.
    private static Area AreaOf(IntPtr monitor)
    {
        var free = InfoOf(monitor).Free;
        foreach (var app in AllApps())
            if (GetProp(app, OwnMonitor) == monitor) return free with { Top = Math.Min(free.Top, (int)GetProp(app, OwnTop)) };
        return free;
    }

    // Decides who reserves the band, and does it if that is this app. Calling it again without a change does nothing.
    private void Arrange()
    {
        bool changed;
        // Only one app may decide at a time. Otherwise both could reserve a band when they start together at sign-in.
        using var turn = new Mutex(false, @"Local\" + Title);
        bool mine = false;
        try { mine = turn.WaitOne(1000); }
        // The other app was stopped in the middle of this. Its turn is over, so it is this app's turn now.
        catch (AbandonedMutexException) { mine = true; }
        try
        {
            IntPtr me = _window.Handle;
            FindWish();
            changed = Note(WishMonitor, _wishMonitor) | Note(WishHeight, _wishHeight) | Note(StripHigh, _stripHeight);

            var others = AllApps().Where(app => app != me).ToList();
            // If both have a band on the same monitor, the one with the lower window number keeps it.
            bool otherHasIt = others.Any(app => GetProp(app, OwnMonitor) == _wishMonitor && (_ownMonitor != _wishMonitor || app < me));
            if (_wishMonitor == IntPtr.Zero || otherHasIt) Release();
            // The band must be high enough for the higher of the two strips.
            else Reserve(_wishMonitor, others.Where(app => GetProp(app, WishMonitor) == _wishMonitor).Select(app => (int)GetProp(app, WishHeight)).Append(_wishHeight).Max());

            // Strips stand in the middle of the band. The highest one decides, so that all of them fit.
            int highest = others.Where(app => GetProp(app, WishMonitor) == _ownMonitor).Select(app => (int)GetProp(app, StripHigh)).Append(_stripHeight).Max();
            changed |= Note(OwnMonitor, _ownMonitor) | Note(OwnTop, _ownMonitor == IntPtr.Zero ? 0 : _reserved.Top + (_reserved.Height - highest) / 2);
            // Tell the other app only about real changes; it answers in the same way, so this ends by itself.
            if (changed) foreach (var app in others) PostMessage(app, Changed, 0, 0);
        }
        finally { if (mine) turn.ReleaseMutex(); }
        _moveStrip();
    }

    // Asks Windows for the band. Windows moves it down if something else, such as a taskbar, is already at the top.
    // WARNING: changes the space that all programs may use on this monitor. Windows gives it back when the band is released.
    private void Reserve(IntPtr monitor, int height)
    {
        var bar = NewBar();
        if (!_registered) _registered = SHAppBarMessage(0 /* register */, ref bar) != 0;
        if (!_registered) return;
        var whole = InfoOf(monitor).Whole;
        bar.Edge = 1; // top
        bar.Place = whole with { Bottom = whole.Top + height };
        SHAppBarMessage(2 /* ask for a free place */, ref bar);
        bar.Place = bar.Place with { Bottom = bar.Place.Top + height };
        if (_ownMonitor == monitor && bar.Place == _reserved) return;
        SHAppBarMessage(3 /* take it */, ref bar);
        (_ownMonitor, _reserved) = (monitor, bar.Place);
    }

    // Gives the space back to Windows.
    private void Release()
    {
        if (_registered)
        {
            var bar = NewBar();
            SHAppBarMessage(1 /* remove */, ref bar);
        }
        (_registered, _ownMonitor, _reserved) = (false, IntPtr.Zero, default);
    }

    // Windows' form for talking about the band, filled in with the hidden window that speaks for this app.
    private BarData NewBar() => new() { Size = Marshal.SizeOf<BarData>(), Window = _window.Handle, Message = BarMessage };

    // Reacts to news from the other app and from Windows. The work is done a moment later, because Windows must not be asked
    // for changes while it is still reporting one, and because several reports often arrive together.
    private IntPtr OnMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int settingChanged = 0x001A, workArea = 0x002F, barsMoved = 1;
        if (message == TaskbarRestarted) (_registered, _ownMonitor, _reserved) = (false, IntPtr.Zero, default);
        else if (message != Changed && !(message == BarMessage && wParam == barsMoved) && !(message == settingChanged && wParam == workArea)) return IntPtr.Zero;
        if (_waiting) return IntPtr.Zero;
        _waiting = true;
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _waiting = false;
            if (!_window.IsDisposed) Arrange();
        });
        return IntPtr.Zero;
    }

    // Attaches a number to this app's hidden window for the other app to read. Returns true if it is a new value.
    private bool Note(string name, IntPtr value)
    {
        if (GetProp(_window.Handle, name) == value) return false;
        SetProp(_window.Handle, name, value);
        return true;
    }

    // The hidden windows of all running apps that contain this file.
    private static IEnumerable<IntPtr> AllApps()
    {
        for (IntPtr app = FindWindowEx(0, 0, null, Title); app != 0; app = FindWindowEx(0, app, null, Title)) yield return app;
    }

    // The whole monitor, and the part that is not reserved by the taskbar or a band.
    private static (Area Whole, Area Free) InfoOf(IntPtr monitor)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(monitor, ref info);
        return (info.Whole, info.Free);
    }

    // Gives the band back, or leaves it to the other app, when this app ends.
    public void Dispose()
    {
        if (_window.IsDisposed) return;
        Want(null, 0);
        foreach (string name in new[] { WishMonitor, WishHeight, OwnMonitor, OwnTop, StripHigh, StripMonitor, StripLeft, StripWidth }) RemoveProp(_window.Handle, name);
        // The other strip can go back to its own place.
        foreach (var app in AllApps()) if (app != _window.Handle) PostMessage(app, Changed, 0, 0);
        _window.Dispose();
    }

    // Declarations of the Windows functions used above.
    private record struct Point(int X, int Y);
    [StructLayout(LayoutKind.Sequential)]
    private struct BarData { public int Size; public IntPtr Window; public int Message, Edge; public Area Place; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Area Whole, Free; public int Flags; }
    [DllImport("shell32.dll")] private static extern nint SHAppBarMessage(int what, ref BarData bar);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int kind, out int x, out int y);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point point, int how);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, int how);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int RegisterWindowMessage(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? kind, string title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr window, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(IntPtr window, string name, IntPtr value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr RemoveProp(IntPtr window, string name);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
}
