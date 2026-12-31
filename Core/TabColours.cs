// Finds out which colour the terminal tab of each session has. Windows Terminal tells other programs nothing about colours, and
// they can come from many places: the menu of a tab, the terminal's settings, or a program running in the tab. So the colour is
// taken from where it always is right: the drawing of the row of tabs.
// Windows hands over that drawing on request, also if other windows cover the terminal. It stays in memory for a few
// milliseconds and is never saved. Only single points beside the text are looked at, not what is written there.
using System.Runtime.InteropServices;
using System.Windows;

namespace VitalSignsStrip.Core;

public sealed class TabColours(TerminalLocator terminals)
{
    // How often to look at a terminal: often while the user works in it, because that is when colours change, else rarely.
    public static readonly TimeSpan Often = TimeSpan.FromSeconds(2), Rarely = TimeSpan.FromSeconds(15);
    // A look can fail for a moment, for example while tabs are moving. It is repeated soon, but only so many times in a row: in full
    // screen, for example, there are no tabs to see for a long time.
    private const int QuickRepeats = 3;

    // What is known about the row of tabs of each terminal window.
    private readonly Dictionary<IntPtr, TabRow> _rows = [];
    // The result: process number of a session -> colour of its tab. It is replaced as a whole and never changed, because the
    // window reads it on another thread.
    private volatile IReadOnlyDictionary<int, TabColour> _latest = new Dictionary<int, TabColour>();

    // One terminal window. Colours has the tabs whose colour is known, with nothing for a tab without a colour of its own.
    private sealed class TabRow
    {
        public Moment LookedAt;
        public bool WasInFront;
        public int Failed;
        public HashSet<string> Tabs = [];
        public Dictionary<string, TabColour?> Colours = [];
        // A line of points through the upper edge of the tabs, above their text, as it was at the last look. As long as it is the
        // same, no colour has changed and no other tab was selected. It is empty if the next look has to be a full one.
        public int[]? Line;
        public int LineLeft, LineTop, WindowWidth, Height;
    }

    // The colour of a session's tab, or nothing if it has none or it is not known.
    public TabColour? Of(SessionInfo session) => _latest.TryGetValue(session.Pid, out var colour) ? colour : null;

    // Looks at the terminals of these sessions, each only if it is time for it. Not to be called from the window's thread,
    // because a terminal can take long to answer, nor twice at the same time.
    public void Look(IReadOnlyList<SessionInfo> sessions)
    {
        var inWindows = sessions.Where(s => s.TerminalWindow != IntPtr.Zero).GroupBy(s => s.TerminalWindow).ToList();
        foreach (IntPtr closed in _rows.Keys.Except(inWindows.Select(w => w.Key)).ToList()) _rows.Remove(closed);

        IntPtr front = GetForegroundWindow();
        foreach (var inWindow in inWindows)
        {
            if (!_rows.TryGetValue(inWindow.Key, out var row)) _rows[inWindow.Key] = row = new TabRow();
            row.WasInFront |= inWindow.Key == front;
            bool hasNewTab = inWindow.Any(s => terminals.TabOf(s.Pid) is { } tab && !row.Tabs.Contains(tab));
            if (!hasNewTab && Moment.Now - row.LookedAt < PauseFor(row.WasInFront, row.Failed)) continue;
            // A minimized window is not drawn, so what is known stays. One that hangs would hold up this thread.
            if (IsIconic(inWindow.Key) || IsHungAppWindow(inWindow.Key)) continue;
            (row.LookedAt, row.WasInFront) = (Moment.Now, inWindow.Key == front);
            try { LookAt(inWindow.Key, row, fully: hasNewTab); }
            // The window closed meanwhile or does not answer. As in TerminalLocator, it is simply tried again later.
            catch (Exception) { row.Line = null; }
            row.Failed = row.Line == null ? row.Failed + 1 : 0;
            // A tab that is not there any more was moved to another window. It gets another number there, which has to be learned.
            if (row.Tabs.Count > 0)
                foreach (var s in inWindow)
                    if (terminals.TabOf(s.Pid) is { } gone && !row.Tabs.Contains(gone)) terminals.ForgetTab(s.Pid);
        }

        var found = new Dictionary<int, TabColour>();
        foreach (var s in sessions)
            if (_rows.TryGetValue(s.TerminalWindow, out var row) && TabIn(row, s, sessions) is { } tab && row.Colours.GetValueOrDefault(tab) is { } colour)
                found[s.Pid] = colour;
        _latest = found;
    }

    // How long to wait between two looks at a terminal. "failed" is the number of looks in a row that did not see all tabs.
    public static TimeSpan PauseFor(bool wasInFront, int failed) => failed > QuickRepeats ? Rarely : wasInFront || failed > 0 ? Often : Rarely;

    // Which tab a session is in: the one it was seen in, or else the only one that belongs to no other session.
    private string? TabIn(TabRow row, SessionInfo session, IReadOnlyList<SessionInfo> sessions)
    {
        if (terminals.TabOf(session.Pid) is { } known) return known;
        var others = sessions.Where(s => s.Pid != session.Pid).Select(s => terminals.TabOf(s.Pid)).ToHashSet();
        var free = row.Tabs.Where(t => !others.Contains(t)).ToList();
        return free.Count == 1 ? free[0] : null;
    }

    // One look at a terminal window. Comparing the drawing costs about a millisecond; only if it differs is the terminal asked for
    // its tabs, which costs about twenty times as much.
    private static void LookAt(IntPtr window, TabRow row, bool fully)
    {
        double scale = GetDpiForWindow(window) / 96.0;
        // Enough for the row of tabs, also if the terminal shows it below a title bar.
        int most = (int)(100 * scale);
        using var before = Picture.Take(window, row.Line != null && !fully ? row.Height : most);
        if (before == null) return;
        if (row.Line != null && !fully && before.Width == row.WindowWidth && before.HasLine(row.LineLeft, row.LineTop, row.Line)) return;
        row.Line = null;

        var tabs = TerminalLocator.TabsOf(window);
        // In full screen and in the focus mode, the row of tabs is hidden. The colours stay as they were.
        var visible = tabs.Where(t => !t.IsHidden && t.Bounds is { IsEmpty: false, Width: > 0, Height: > 0 }).ToList();
        if (visible.Count == 0) return;
        using var picture = Picture.Take(window, most);
        if (picture == null) return;
        // From here on, places are counted from the corner of the window, as in the picture.
        Rect Within(Rect r) => new(r.X - picture.Left, r.Y - picture.Top, r.Width, r.Height);
        var places = visible.Select(t => Within(t.Bounds)).ToList();
        int left = Math.Max(0, (int)places.Min(p => p.Left)), right = Math.Min(picture.Width, (int)places.Max(p => p.Right));
        int top = LineIn(places[0]), below = (int)(places.Max(p => p.Bottom) + 5 * scale);
        if (right <= left || top < 0 || below >= picture.Height) return;
        // If the row changed between the two pictures, the answer of the terminal may belong to neither. The next look starts afresh.
        int[] line = picture.Line(left, right - left, top);
        if (before.Height <= top || before.Width != picture.Width || !before.HasLine(left, top, line)) return;

        // A tab under the mouse is drawn in yet another way, so its colour is taken at a later look.
        bool hasMouse = GetCursorPos(out var mouse);
        bool all = true;
        var colours = new Dictionary<string, TabColour?>();
        for (int i = 0; i < visible.Count; i++)
        {
            var tab = visible[i];
            bool isPointedAt = hasMouse && !tab.IsSelected && tab.Bounds.Contains(new Point(mouse.X, mouse.Y));
            if (!isPointedAt && TryRead(picture.At, places[i], below, picture.Width, tab.IsSelected, out var colour))
                colours[tab.Id] = Steady(row.Colours.GetValueOrDefault(tab.Id), colour);
            else all = false;
        }
        // Tabs that are scrolled out of sight or could not be read keep the colour they had.
        foreach (var tab in tabs)
            if (!colours.ContainsKey(tab.Id) && row.Colours.TryGetValue(tab.Id, out var known)) colours[tab.Id] = known;
        (row.Tabs, row.Colours) = (tabs.Select(t => t.Id).ToHashSet(), colours);
        // Without the line, the next look asks for the tabs again.
        if (all) (row.Line, row.LineLeft, row.LineTop, row.WindowWidth, row.Height) = (line, left, top, picture.Width, below + 1);
    }

    // The height at which a tab shows only its colour: below its edge and above its text.
    private static int LineIn(Rect tab) => (int)(tab.Top + tab.Height / 8);

    // Reads the colour of one tab from a picture. "at" gives the colour of a point, and "below" is a height just under the tabs,
    // where the terminal keeps an empty margin around its text. Returns false if the points don't fit a tab.
    public static bool TryRead(Func<int, int, TabColour> at, Rect tab, int below, int width, bool isSelected, out TabColour? chosen)
    {
        chosen = null;
        // Partly outside the picture, for example while tabs are being scrolled.
        if (tab.Left < 0 || tab.Right > width) return false;
        // The colour that most of some points have, so that a single odd one doesn't matter.
        TabColour Most(double from, double to, int y) =>
            Enumerable.Range(0, 9).Select(i => at((int)(from + (to - from) * i / 8), y)).GroupBy(c => c).MaxBy(same => same.Count())!.Key;
        var drawn = Most(tab.Left + tab.Width * 0.25, tab.Left + tab.Width * 0.75, LineIn(tab));
        // The corners of a tab are round, so in its very corner the row behind it can be seen.
        var row = at((int)tab.Left + 1, (int)tab.Top + 1);
        var terminal = Most(width * 0.2, width * 0.8, below);
        return TabColour.TryWorkOut(drawn, row, terminal, isSelected, out chosen);
    }

    // The colour of a tab that is not selected can only be worked out roughly. If it is still about the same as before, the earlier
    // one stays, so that the list doesn't change a little with every change of tabs.
    private static TabColour? Steady(TabColour? before, TabColour? now) => before is { } b && now is { } n && b.IsCloseTo(n, 6) ? before : now;

    // The upper part of a window as Windows draws it, also if it is covered. It holds memory of Windows, so it has to be disposed of.
    private sealed class Picture : IDisposable
    {
        private IntPtr _canvas, _bitmap, _former, _points;
        public int Left { get; private init; }
        public int Top { get; private init; }
        public int Width { get; private init; }
        public int Height { get; private init; }

        // Takes the picture, or returns nothing if Windows can't.
        public static Picture? Take(IntPtr window, int height)
        {
            if (!GetWindowRect(window, out var r) || r.Right <= r.Left || height <= 0) return null;
            var picture = new Picture { Left = r.Left, Top = r.Top, Width = r.Right - r.Left, Height = Math.Min(height, r.Bottom - r.Top) };
            if (picture.Draw(window)) return picture;
            picture.Dispose();
            return null;
        }

        // Has the window drawn into a piece of memory with 4 bytes for each point, the top line first.
        private bool Draw(IntPtr window)
        {
            var head = new BitmapHead { Size = Marshal.SizeOf<BitmapHead>(), Width = Width, Height = -Height, Planes = 1, BitsPerPoint = 32 };
            _canvas = CreateCompatibleDC(IntPtr.Zero);
            _bitmap = CreateDIBSection(_canvas, ref head, 0, out _points, IntPtr.Zero, 0);
            if (_canvas == IntPtr.Zero || _bitmap == IntPtr.Zero) return false;
            _former = SelectObject(_canvas, _bitmap);
            // 2: also what the graphics processor draws. Without it, a terminal comes out black.
            bool drawn = PrintWindow(window, _canvas, 2);
            GdiFlush();
            return drawn;
        }

        public TabColour At(int x, int y)
        {
            int point = PointAt(x, y);
            return new((byte)(point >> 16), (byte)(point >> 8), (byte)point);
        }

        // The points of a line, or whether they are the same as those.
        public int[] Line(int left, int length, int y) => Enumerable.Range(left, length).Select(x => PointAt(x, y)).ToArray();
        public bool HasLine(int left, int y, int[] line)
        {
            for (int i = 0; i < line.Length; i++)
                if (PointAt(left + i, y) != line[i]) return false;
            return true;
        }

        // One point. Outside the picture there is only black.
        private int PointAt(int x, int y) =>
            x < 0 || y < 0 || x >= Width || y >= Height ? 0 : Marshal.ReadInt32(_points, (y * Width + x) * 4) & 0xFFFFFF;

        // Gives the memory back to Windows.
        public void Dispose()
        {
            if (_former != IntPtr.Zero) SelectObject(_canvas, _former);
            if (_bitmap != IntPtr.Zero) DeleteObject(_bitmap);
            if (_canvas != IntPtr.Zero) DeleteDC(_canvas);
            _former = _bitmap = _canvas = _points = IntPtr.Zero;
        }
    }

    // Declarations of the Windows functions used above.
    [StructLayout(LayoutKind.Sequential)] private struct Box { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Place { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHead
    {
        public int Size, Width, Height;
        public short Planes, BitsPerPoint;
        public int Compression, ImageSize, PerMetreX, PerMetreY, Used, Important;
    }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Place place);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Box box);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr canvas, uint kind);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr like);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr canvas, ref BitmapHead head, uint colours, out IntPtr points, IntPtr file, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr canvas, IntPtr thing);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr thing);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr canvas);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
}
