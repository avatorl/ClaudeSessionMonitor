// Finds the Windows Terminal window and tab a session runs in, and brings them to the front when asked.
// Windows Terminal creates a hidden "PseudoConsoleWindow" per tab. It belongs to the visible window and
// carries the number of the first process in that tab, which links a session to its window.
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;

namespace VitalSignsStrip.Core;

public sealed class TerminalLocator
{
    private const string TerminalClass = "CASCADIA_HOSTING_WINDOW_CLASS";
    private readonly Dictionary<int, List<int>> _ancestors = [];
    // Process number of a session -> Id of its tab. Used from several threads at once.
    private readonly ConcurrentDictionary<int, string> _tabOf = [];
    private Moment _learnAgainAt;
    private TimeSpan _learnPause;
    private HashSet<int> _notLearned = [];

    // Returns the terminal window of each given session process. Sessions that run elsewhere (such as in an editor)
    // are left out.
    public IReadOnlyDictionary<int, IntPtr> Find(IReadOnlyList<int> pids)
    {
        // Forget ended processes. Windows reuses their numbers, and a new process has other parents.
        foreach (int old in _ancestors.Keys.Except(pids).ToList()) _ancestors.Remove(old);

        // Go through the hidden windows of all tabs once: number of the tab's first process -> visible terminal window.
        var tabs = new Dictionary<int, IntPtr>();
        for (IntPtr w = IntPtr.Zero; (w = FindWindowEx(IntPtr.Zero, w, "PseudoConsoleWindow", null)) != IntPtr.Zero;)
        {
            IntPtr root = GetAncestor(w, 3 /* the visible window it belongs to */);
            GetWindowThreadProcessId(w, out uint owner);
            if (ClassOf(root) == TerminalClass) tabs[(int)owner] = root;
        }

        var found = new Dictionary<int, IntPtr>();
        foreach (int pid in pids)
        {
            // The parents are remembered from the first look; a parent that exits later is still the right link.
            if (!_ancestors.TryGetValue(pid, out var chain)) _ancestors[pid] = chain = Ancestors(pid);
            foreach (int parent in chain)
                if (tabs.TryGetValue(parent, out IntPtr window))
                {
                    found[pid] = window;
                    break;
                }
        }
        return found;
    }

    // Remembers which tab each session is in, while the tab's title still shows the session's name. Commands that Claude
    // runs can change the title at any moment, but Windows' own number for the tab stays the same.
    // This asks the terminal for its tabs, which is slower than the rest. So sessions that are known are skipped, and the
    // others are tried after 5 seconds, then 10, 20 and so on up to a minute: a tab that the user renamed may never match.
    // It may run at the same time as the other methods.
    public void LearnTabs(IReadOnlyList<SessionInfo> sessions)
    {
        foreach (int old in _tabOf.Keys.Except(sessions.Select(s => s.Pid))) _tabOf.TryRemove(old, out _);
        var unknown = sessions.Where(s => s.TerminalWindow != IntPtr.Zero && !_tabOf.ContainsKey(s.Pid)).ToList();
        if (unknown.Count == 0) return;
        // A session that was not there before is tried at once.
        if (!unknown.All(s => _notLearned.Contains(s.Pid))) _learnPause = TimeSpan.Zero;
        else if (Moment.Now < _learnAgainAt) return;
        _notLearned = unknown.Select(s => s.Pid).ToHashSet();
        _learnPause = _learnPause == TimeSpan.Zero ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(Math.Min(60, _learnPause.TotalSeconds * 2));
        _learnAgainAt = Moment.Now + _learnPause;
        foreach (var inWindow in unknown.GroupBy(s => s.TerminalWindow))
        {
            try
            {
                var tabs = TabsOf(inWindow.Key);
                foreach (var session in inWindow.Where(s => HasOwnName(s, sessions)))
                    if (ByTitle(tabs, session.Name) is { } tab) _tabOf[session.Pid] = tab.Id;
            }
            // The window closed meanwhile or does not answer. The accessibility service can fail in many ways, and none
            // of them matters here: it is simply tried again later.
            catch (Exception) { }
        }
    }

    // Windows' number for the tab a session is in, if it was found already, and a way to have it looked for again.
    internal string? TabOf(int pid) => _tabOf.GetValueOrDefault(pid);
    internal void ForgetTab(int pid) => _tabOf.TryRemove(pid, out _);

    // Whether no other session in the same window has this name. Otherwise the title of a tab doesn't tell whose it is.
    private static bool HasOwnName(SessionInfo session, IReadOnlyList<SessionInfo> sessions) =>
        !sessions.Any(s => s.Pid != session.Pid && s.TerminalWindow == session.TerminalWindow && s.Name == session.Name);

    // Brings a session's window to the front and selects its tab. "sessions" are all running sessions.
    // Returns false if the window is up but the tab could not be identified.
    public bool Show(SessionInfo session, IReadOnlyList<SessionInfo> sessions)
    {
        IntPtr window = session.TerminalWindow;
        BringForward(window);
        try
        {
            var tabs = TabsOf(window);
            if (Identify(tabs, session, HasOwnName(session, sessions)) is not { } tab) return false;
            _tabOf[session.Pid] = tab.Id;
            Select(tab);
            return true;
        }
        // As above, no failure of the accessibility service should be able to stop this app.
        catch (Exception) { return false; }
    }

    // Brings forward the tab that displays a background session. Such a session has no terminal window of its own, and a
    // tab can switch from one session to another, so only the title counts, at the moment of the click. All terminal
    // windows are searched. Returns false if not exactly one tab carries the session's name.
    public static bool ShowByTitle(string name)
    {
        try
        {
            var matches = new List<(IntPtr Window, Tab Tab)>();
            for (IntPtr w = IntPtr.Zero; (w = FindWindowEx(IntPtr.Zero, w, TerminalClass, null)) != IntPtr.Zero;)
                if (ByTitle(TabsOf(w), name) is { } found) matches.Add((w, found));
            if (matches.Count != 1) return false;
            BringForward(matches[0].Window);
            Select(matches[0].Tab);
            return true;
        }
        // As above, no failure of the accessibility service should be able to stop this app.
        catch (Exception) { return false; }
    }

    // Restores a minimized window and puts it in front.
    private static void BringForward(IntPtr window)
    {
        if (IsIconic(window)) ShowWindow(window, 9 /* restore */);
        SetForegroundWindow(window);
    }

    // Selecting a tab that is already selected would move the keyboard from the terminal to the tab's title. The user
    // could then not answer Claude without clicking into the terminal first.
    private static void Select(Tab tab)
    {
        var choice = (SelectionItemPattern)tab.Element.GetCurrentPattern(SelectionItemPattern.Pattern);
        if (!choice.Current.IsSelected) choice.Select();
    }

    // Works out which tab a session is in, from the most to the least certain clue.
    private Tab? Identify(List<Tab> tabs, SessionInfo session, bool hasOwnName)
    {
        // The tab it was seen in before. It is not found if the tab was moved to another window since.
        if (_tabOf.TryGetValue(session.Pid, out string? known) && tabs.Find(t => t.Id == known) is { } remembered) return remembered;
        if (hasOwnName && ByTitle(tabs, session.Name) is { } titled) return titled;
        // If all tabs but one belong to other sessions, it must be that one.
        var others = _tabOf.Where(t => t.Key != session.Pid).Select(t => t.Value).ToHashSet();
        var free = tabs.Where(t => !others.Contains(t.Id)).ToList();
        return free.Count == 1 ? free[0] : null;
    }

    // Finds the only tab with this name as its title. Claude puts a status symbol and a space before the name.
    private static Tab? ByTitle(List<Tab> tabs, string name)
    {
        var matches = tabs.Where(t => t.Title == name || t.Title.Split(' ', 2)[^1] == name).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    // Asks Windows' accessibility service for the tabs of a terminal window. Everything about them is requested together with the
    // tabs, because a question of its own for each value takes more than twice the processor time.
    internal static List<Tab> TabsOf(IntPtr window)
    {
        var root = AutomationElement.FromHandle(window);
        var ask = new CacheRequest();
        foreach (var value in new[] { AutomationElement.NameProperty, AutomationElement.BoundingRectangleProperty, AutomationElement.IsOffscreenProperty, SelectionItemPattern.IsSelectedProperty })
            ask.Add(value);
        using (ask.Activate())
            return root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem))
                .Cast<AutomationElement>()
                .Select(t => new Tab(string.Join('.', t.GetRuntimeId()), t.Cached.Name.Trim(), t, t.Cached.BoundingRectangle,
                    t.GetCachedPropertyValue(SelectionItemPattern.IsSelectedProperty) is true, t.Cached.IsOffscreen))
                .ToList();
    }

    // One terminal tab. Id is Windows' number for it, which stays the same for as long as the tab is open. Bounds is its place on
    // the screen, and IsHidden says that it is scrolled out of sight.
    internal sealed record Tab(string Id, string Title, AutomationElement Element, Rect Bounds, bool IsSelected, bool IsHidden);

    // Lists a process and the processes that started it, nearest first.
    private static List<int> Ancestors(int pid)
    {
        // Ask Windows for a list of all processes, and note for each one which process started it.
        var parents = new Dictionary<int, int>();
        IntPtr list = CreateToolhelp32Snapshot(2 /* processes */, 0);
        if (list != new IntPtr(-1))
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (bool more = Process32First(list, ref entry); more; more = Process32Next(list, ref entry))
                parents[(int)entry.Pid] = (int)entry.ParentPid;
            CloseHandle(list);
        }
        // Follow the parents upwards. Numbers up to 4 belong to Windows itself. The limit of 8 and the check for repeats
        // prevent an endless walk, because a reused process number can make the chain a circle.
        var chain = new List<int> { pid };
        while (chain.Count < 8 && parents.TryGetValue(chain[^1], out int parent) && parent > 4 && !chain.Contains(parent))
            chain.Add(parent);
        return chain;
    }

    // Asks Windows what kind of window this is.
    private static string ClassOf(IntPtr window)
    {
        var name = new StringBuilder(128);
        GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    // Declarations of the Windows functions used above.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, Pid;
        public IntPtr HeapId;
        public uint ModuleId, Threads, ParentPid;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int size);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint kind);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("kernel32.dll")] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")] private static extern bool Process32First(IntPtr list, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")] private static extern bool Process32Next(IntPtr list, ref ProcessEntry entry);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
