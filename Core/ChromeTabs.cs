// Finds the groups of tabs that Claude has open in Chrome, and brings one to the front when asked. It asks Windows' accessibility
// service, through which screen readers read the tabs, too. It only looks at the row of tabs, never into a web page.
// The names of the parts below are Chrome's own (seen in Chrome 159) and not documented, so an update of Chrome can change
// them. Then no groups are found, and the list only knows from the logs that Claude uses Chrome.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace VitalSignsStrip.Core;

// "isChrome" says whether a process, given by its number, is the browser to look at. Without it, that is every "chrome".
public sealed class ChromeTabs(Func<int, bool>? isChrome = null)
{
    private const string WindowClass = "Chrome_WidgetWin_1", StripClass = "TabContainer", HeadingClass = "TabGroupHeader", TabClass = "Tab";
    // A window without a row of tabs, such as a small pop-up, is asked again only after this time.
    private static readonly TimeSpan AskAgain = TimeSpan.FromSeconds(30);
    // Finding the row of tabs takes many questions, reading it only one, so it is remembered for each window. Many other
    // programs are built with the same parts as Chrome; for their windows it is only remembered that they are not Chrome's.
    private readonly Dictionary<IntPtr, Known> _windows = [];
    private sealed record Known(int Pid, bool IsChrome, AutomationElement? Strip, Moment AskAgainAt);

    // Looks at all windows of Chrome and returns Claude's groups. "names" are the names of the running sessions, because a
    // group can carry one. This can take a while if Chrome is busy, so it must not run on the window's own thread.
    public IReadOnlyList<ChromeGroup> Look(IReadOnlySet<string> names)
    {
        var found = new List<ChromeGroup>();
        var seen = new HashSet<IntPtr>();
        foreach (IntPtr window in Windows())
        {
            seen.Add(window);
            if (StripOf(window) is not { } strip) continue;
            try { found.AddRange(GroupsIn(strip, names, forClick: false).Select(g => new ChromeGroup(g.Id, window, g.State, g.Tabs.ConvertAll(t => t.Name)))); }
            // The window closed or was rebuilt meanwhile, or it does not answer. The accessibility service can fail in many ways,
            // and none of them matters here: the row of tabs is looked for again next time.
            catch (Exception) { _windows.Remove(window); }
        }
        foreach (IntPtr closed in _windows.Keys.Where(w => !seen.Contains(w)).ToList()) _windows.Remove(closed);
        return found;
    }

    // Brings a group's window to the front and selects the tab whose page has this title, or else one of the group's tabs.
    // Returns false if the group is not there any more. It keeps nothing, so it may run at the same time as a look.
    public static bool Show(ChromeGroup group, string title, IReadOnlySet<string> names)
    {
        BringForward(group.Window);
        try
        {
            if (FindStrip(group.Window) is not { } strip) return false;
            Group? Find() => GroupsIn(strip, names, forClick: true).Find(g => g.Id == group.Id);
            if (Find() is not { } shown) return false;
            // A group that is folded up hides its tabs. After unfolding it, Chrome needs a moment until they are there.
            bool pressed = false;
            for (int i = 0; i < 20 && IsFolded(shown); i++)
            {
                // A window that was minimized is not in its place at once, so this is tried until the heading can be reached.
                pressed = pressed || Press(group.Window, shown.Heading!);
                Thread.Sleep(75);
                if (Find() is not { } now) return false;
                shown = now;
            }
            var tabs = shown.Tabs.Where(t => t.Element != null).Select(t => (t.Name, Choice: (SelectionItemPattern)t.Element!.GetCurrentPattern(SelectionItemPattern.Pattern))).ToList();
            if (tabs.Count == 0) return false;
            int wanted = title == "" ? -1 : tabs.FindIndex(t => t.Name.StartsWith(title, StringComparison.Ordinal));
            // Without the right title, a tab of the group that is open already is as good as any.
            if (wanted < 0) wanted = Math.Max(0, tabs.FindIndex(t => t.Choice.Current.IsSelected));
            if (!tabs[wanted].Choice.Current.IsSelected) tabs[wanted].Choice.Select();
            return true;
        }
        // As above, no failure of the accessibility service should be able to stop this app.
        catch (Exception) { return false; }
    }

    // Whether a group is folded up.
    private static bool IsFolded(Group group) => group.Heading!.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out object fold)
        && ((ExpandCollapsePattern)fold).Current.ExpandCollapseState == ExpandCollapseState.Collapsed;

    // Clicks on the heading of a group, which unfolds it. Chrome refuses the request that is meant for this (seen in version 159),
    // so its window gets the same messages as from a real click. The user's mouse stays where it is.
    // WARNING: a click in the wrong place could open or close something else. So it goes to the middle of the heading, whose place
    // was asked for just before, only to this window, and only while the group is folded. Returns false if the place is not in the window.
    private static bool Press(IntPtr window, AutomationElement heading)
    {
        var place = heading.Current.BoundingRectangle;
        if (place.IsEmpty || IsIconic(window) || !GetClientRect(window, out var inside)) return false;
        var point = new Point { X = (int)(place.X + place.Width / 2), Y = (int)(place.Y + place.Height / 2) };
        if (!ScreenToClient(window, ref point) || point.X < 0 || point.Y < 0 || point.X >= inside.Right || point.Y >= inside.Bottom) return false;
        IntPtr at = point.Y << 16 | point.X;
        return PostMessage(window, 0x0201 /* left button down */, 1, at) && PostMessage(window, 0x0202 /* and up */, 0, at);
    }

    // Brings the Chrome window to the front that was used last. Returns false if Chrome has none.
    public static bool ShowAny()
    {
        // Windows lists its windows from the front to the back.
        IntPtr window = Windows().FirstOrDefault(w => IsChromeProcess(OwnerOf(w)));
        if (window == IntPtr.Zero) return false;
        BringForward(window);
        return true;
    }

    // One group while it is being read. The elements are only there for a click. "Named" are the titles that the heading lists.
    private sealed record Group(string Id, GroupState State, string Title, AutomationElement? Heading, List<(string Name, AutomationElement? Element)> Tabs, List<string> Named);

    // Reads a row of tabs with a single question. The heading of a group comes before its tabs, and each tab names its group:
    // "Title of the page - Part of group ⌛Claude". The words between depend on Chrome's language, so only the group's name counts.
    // The tabs of a folded group are not there, but its heading then names all of them.
    private static List<Group> GroupsIn(AutomationElement strip, IReadOnlySet<string> names, bool forClick)
    {
        var request = new CacheRequest { AutomationElementMode = forClick ? AutomationElementMode.Full : AutomationElementMode.None };
        request.Add(AutomationElement.NameProperty);
        request.Add(AutomationElement.ClassNameProperty);
        request.Add(AutomationElement.RuntimeIdProperty);
        AutomationElementCollection parts;
        using (request.Activate()) parts = strip.FindAll(TreeScope.Children, HeadingsAndTabs);

        var groups = new List<Group>();
        Group? current = null;
        foreach (AutomationElement part in parts)
        {
            string name = part.Cached.Name ?? "";
            if (part.Cached.ClassName == HeadingClass)
            {
                current = Recognise(name, names) is { } claude
                    ? new(string.Join('.', (int[])part.GetCachedPropertyValue(AutomationElement.RuntimeIdProperty)), claude.State, claude.Title, forClick ? part : null, [],
                        name.Split('•').Skip(1).Select(t => BeforeLastDash(t).Trim(' ', ',')).Where(t => t != "").ToList())
                    : null;
                if (current != null) groups.Add(current);
            }
            else if (current != null && name.LastIndexOf(current.Title, StringComparison.Ordinal) is >= 0 and var at) current.Tabs.Add((BeforeLastDash(name[..at]), forClick ? part : null));
        }
        foreach (var group in groups.Where(g => g.Tabs.Count == 0)) group.Tabs.AddRange(group.Named.Select(t => (t, (AutomationElement?)null)));
        return groups;
    }
    // Leaves out what Chrome adds to a title, such as " - Collapsed".
    private static string BeforeLastDash(string text) => text.LastIndexOf(" - ", StringComparison.Ordinal) is > 0 and var dash ? text[..dash] : text;
    private static readonly Condition HeadingsAndTabs = new OrCondition(
        new PropertyCondition(AutomationElement.ClassNameProperty, HeadingClass), new PropertyCondition(AutomationElement.ClassNameProperty, TabClass));

    // Tells from the name of a heading whether the group is Claude's, and what the extension says about it. In English the name
    // is " group ⌛Claude - 2 tabs, • Title of a page - Expanded". Returns nothing for the user's own groups. The title is the
    // group's name together with the sign, as it also stands in the names of the tabs.
    public static (GroupState State, string Title)? Recognise(string heading, IReadOnlySet<string> names)
    {
        // Behind the dot comes the title of a page, which can say anything.
        string about = heading.Split('•', 2)[0];
        foreach (string name in names.Where(n => n.Length > 0).Prepend("Claude").Prepend("Claude (MCP)"))
        {
            int at = about.IndexOf(name, StringComparison.Ordinal);
            if (at < 0) continue;
            string before = about[..at], after = about[(at + name.Length)..];
            // The name must end here: "Claude docs" and "Claudette" are groups of the user.
            if (after.Length > 0 && char.IsLetterOrDigit(after[0]) || after.Length > 1 && after[0] == ' ' && char.IsLetterOrDigit(after[1])) continue;
            foreach (var (sign, state) in Signs)
                if (before.EndsWith(sign, StringComparison.Ordinal)) return (state, sign + name);
            // Without a sign, only Claude's own names count, and only as a word by themselves.
            if (name.StartsWith("Claude", StringComparison.Ordinal) && !names.Contains(name) && (before == "" || !char.IsLetterOrDigit(before[^1]))) return (GroupState.Open, name);
        }
        return null;
    }
    // The signs the extension puts in front of a group's name.
    private static readonly (string Sign, GroupState State)[] Signs = [("⌛", GroupState.Working), ("🔔", GroupState.NeedsYou), ("✅", GroupState.Finished)];

    // Returns the row of tabs of a window, looking for it only if it is not known yet.
    private AutomationElement? StripOf(IntPtr window)
    {
        int pid = OwnerOf(window);
        // Windows reuses the numbers of windows, so the process must still be the same.
        if (_windows.TryGetValue(window, out var known) && known.Pid == pid && (!known.IsChrome || known.Strip != null || Moment.Now < known.AskAgainAt)) return known.Strip;
        bool chrome = (isChrome ?? IsChromeProcess)(pid);
        AutomationElement? strip = null;
        try { if (chrome) strip = FindStrip(window); }
        // As above: it is simply tried again later.
        catch (Exception) { }
        _windows[window] = new(pid, chrome, strip, Moment.Now + AskAgain);
        return strip;
    }

    // Goes down into a window level by level until the row of tabs appears. The web page and everything in it is left out:
    // reading it would take long, and Chrome would start to describe all pages for screen readers, which slows it down.
    private static AutomationElement? FindStrip(IntPtr window)
    {
        var request = new CacheRequest();
        request.Add(AutomationElement.ClassNameProperty);
        List<AutomationElement> level = [AutomationElement.FromHandle(window)];
        for (int depth = 0; depth < 10 && level.Count is > 0 and < 100; depth++)
        {
            var next = new List<(string Class, AutomationElement Element)>();
            foreach (var parent in level)
            {
                AutomationElementCollection children;
                using (request.Activate()) children = parent.FindAll(TreeScope.Children, Condition.TrueCondition);
                foreach (AutomationElement child in children)
                {
                    string name = child.Cached.ClassName ?? "";
                    if (name == StripClass) return child;
                    if (!name.Contains("Contents") && !name.Contains("WebView") && !name.Contains("RenderWidget")) next.Add((name, child));
                }
            }
            // Once a part is called after the row of tabs, the others don't matter.
            var close = next.Where(n => n.Class.Contains("TabStrip")).ToList();
            level = (close.Count > 0 ? close : next).ConvertAll(n => n.Element);
        }
        return null;
    }

    // All visible windows of the kind that Chrome and programs built like it have, from the front to the back.
    private static List<IntPtr> Windows()
    {
        var windows = new List<IntPtr>();
        for (IntPtr w = IntPtr.Zero; (w = FindWindowEx(IntPtr.Zero, w, WindowClass, null)) != IntPtr.Zero;)
            if (IsWindowVisible(w)) windows.Add(w);
        return windows;
    }

    // The number of the process a window belongs to, and whether that process is Chrome.
    private static int OwnerOf(IntPtr window)
    {
        GetWindowThreadProcessId(window, out uint pid);
        return (int)pid;
    }
    private static bool IsChromeProcess(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName.Equals("chrome", StringComparison.OrdinalIgnoreCase);
        }
        // It ended just now.
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
    }

    // Restores a minimized window and puts it in front.
    private static void BringForward(IntPtr window)
    {
        if (IsIconic(window)) ShowWindow(window, 9 /* restore */);
        SetForegroundWindow(window);
    }

    // Declarations of the Windows functions used above.
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? title);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Area { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out Area area);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr window, ref Point point);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
