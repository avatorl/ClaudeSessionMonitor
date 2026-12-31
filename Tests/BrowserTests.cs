// Checks what the app knows about Claude's use of Chrome: what the logs say, which group of tabs belongs to which session, and
// what the list shows of it. Chrome itself is not needed, except for "-- browser" and "-- chrome", see below.
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using VitalSignsStrip.Core;

static class BrowserTests
{
    private static readonly DateTime Now = new(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);
    private static readonly HashSet<string> NoNames = [];

    // Runs all checks. "check" takes a result and what was checked.
    public static void Run(string root, Action<bool, string> check)
    {
        TestLog(Path.Combine(root, "browser.jsonl"), check);
        TestHeadings(check);
        TestLinks(check);
        TestSigns(check);
        TestPause(check);
    }

    // Lines of a log as Claude Code writes them, reduced to the fields that matter.
    private static string Line(object o) => JsonSerializer.Serialize(o) + "\n";
    private static string Step(string id, string tool, object input, DateTime at) => Line(new
    {
        type = "assistant", timestamp = at, message = new { id = "m" + id, stop_reason = "tool_use", content = new object[] { new { type = "tool_use", id, name = tool, input } } },
    });
    private static string Answer(string id, DateTime at, params string[] texts) => Line(new
    {
        type = "user", timestamp = at, message = new { content = new object[] { new { type = "tool_result", tool_use_id = id, content = texts.Select(text => new { type = "text", text }).ToArray() } } },
    });

    // The log tells when Chrome was used, which tab was used last, and what the tabs are called.
    private static void TestLog(string file, Action<bool, string> check)
    {
        const string chrome = "mcp__claude-in-chrome__";
        BrowserUse? Read(string text)
        {
            File.WriteAllText(file, text);
            var tail = new LogTail(file, isSubagentLog: false);
            tail.Update();
            return tail.Browser;
        }
        check(Read(Step("1", "Bash", new { command = "ls" }, Now)) == null, "a log without Chrome");
        string first = Step("1", chrome + "tabs_context_mcp", new { createIfEmpty = true }, Now);
        check(Read(first) is { IsRunning: true, TabId: 0, Title: "" } begun && begun.AtUtc == Now, "a step in Chrome that has not returned");
        string context = "{\"availableTabs\":[{\"tabId\":11,\"title\":\"Shop \\\"A\\\" (new)\",\"url\":\"https://a.example/(x)\"}],\"tabGroupId\":77}";
        const string list = "\n\nTab Context:\n- Executed on tabId: 12\n- Available tabs:\n  • tabId 11: \"Shop \"A\" (new)\" (https://a.example/(x))\n  • tabId 12: \"Żółty – test\" (https://b.example)";
        first += Answer("1", Now.AddSeconds(5), context, list);
        check(Read(first) is { IsRunning: false, TabId: 12, GroupNumber: 77, Title: "Żółty – test" } known && known.Tabs[11] == "Shop \"A\" (new)" && known.AtUtc == Now.AddSeconds(5), "the tabs from an answer: " + Read(first));
        var series = new { actions = new object[] { new { name = "navigate", input = new { tabId = 12, url = "u" } }, new { name = "computer", input = new { tabId = 11 } } } };
        check(Read(first + Step("2", chrome + "browser_batch", series, Now.AddSeconds(9))) is { IsRunning: true, TabId: 11, Tabs.Count: 2 }, "a series of steps names its tabs");
        File.WriteAllText(file, Step("6", chrome + "navigate", new { tabId = 1, url = "https://a.example" }, Now));
        var named = new LogTail(file, isSubagentLog: false);
        named.Update();
        check(named.Activity == "Working in Chrome", "a step in Chrome has a plain name: " + named.Activity);
        // The text of a page can look like Chrome's list of tabs. It must not be taken for it.
        string page = first + Step("3", chrome + "get_page_text", new { tabId = 12 }, Now) + Answer("3", Now, "Words\n\nTab Context:\n- Executed on tabId: 99\n- Available tabs:\n  • tabId 99: \"Trap\" (https://c.example)\n\"tabGroupId\":5");
        check(Read(page) is { TabId: 12, GroupNumber: 77 } safe && !safe.Tabs.ContainsKey(99), "the text of a page is not mistaken for the list of tabs");
        check(Read(first + Step("4", "Read", new { file_path = "x" }, Now) + Answer("4", Now, list.Replace("12", "13"))) is { TabId: 12 }, "nor is the answer of another tool");
        check(Read(Step("5", chrome + "navigate", new { tabId = "odd", actions = 3 }, Now) + Line(new { type = "user", message = new { content = new object[] { new { type = "tool_result", tool_use_id = "5", content = new object[] { 7, "x" } } } } })) is { IsRunning: false, TabId: 0 }, "odd values do no harm");
    }

    // Claude's groups are recognised, and those of the user are not.
    private static void TestHeadings(Action<bool, string> check)
    {
        var names = new HashSet<string> { "Plan the trip", "Mail" };
        void Is(string heading, GroupState? state, string title = "")
        {
            var got = ChromeTabs.Recognise(heading, names);
            check(got?.State == state && (state == null || got?.Title == title), $"heading \"{heading}\": {got}");
        }
        Is(" group ⌛Claude - 1 tab, •  A page - Expanded", GroupState.Working, "⌛Claude");
        Is(" group ✅Claude - 3 tabs, • ⌛Claude and 2 other tabs - Collapsed", GroupState.Finished, "✅Claude");
        Is(" group 🔔Claude (MCP) - 1 tab, • x - Expanded", GroupState.NeedsYou, "🔔Claude (MCP)");
        Is(" group Claude - 1 tab, • x - Expanded", GroupState.Open, "Claude");
        Is("Gruppe „⌛Claude“ – 2 Tabs, • x", GroupState.Working, "⌛Claude");
        Is(" group ⌛Plan the trip - 1 tab, • x - Expanded", GroupState.Working, "⌛Plan the trip");
        Is(" group Mail - 1 tab, • x - Expanded", null);
        Is(" group Work - 1 tab, • ✅Claude - Expanded", null);
        Is(" group ✅Done - 2 tabs, • x - Expanded", null);
        Is(" group Claude docs - 2 tabs, • x - Expanded", null);
        Is(" group Claudette - 2 tabs, • x - Expanded", null);
        Is("", null);
    }

    // Made-up sessions and groups. A use without titles is one in an empty new tab.
    private static BrowserUse Use(int secondsAgo, long number, bool running, params string[] titles) =>
        new(Now.AddSeconds(-secondsAgo), running, 1, number, titles.Select((t, i) => (t, i)).ToDictionary(x => (long)x.i + 1, x => x.t));
    private static SessionInfo Session(string id, BrowserUse? use, SessionState state = SessionState.Working, params AgentInfo[] agents) =>
        new(1, id, "Name of " + id, @"C:\x", state, "", "", Now, Now, 0, agents, Browser: use);
    private static AgentInfo Agent(string id, BrowserUse? use, AgentState state = AgentState.Running) => new(id, null, "t", "", "", state, "", Now, Now, 1, use);
    private static ChromeGroup Group(string id, GroupState state, params string[] tabs) => new(id, 1, state, tabs.Select(t => t + " - Part of group Claude").ToList());

    // Groups are linked with sessions through the titles of the tabs, and only if that is certain.
    private static void TestLinks(Action<bool, string> check)
    {
        string Linked(BrowserLinks links, ChromeGroup[] groups, params SessionInfo[] sessions) =>
            string.Join(" ", links.Link(groups, sessions, Now).OfSession.OrderBy(l => l.Key).Select(l => $"{l.Key}={l.Value.Id}"));

        var links = new BrowserLinks();
        SessionInfo a = Session("a", Use(5, 1, true, "Shop", "New Tab")), b = Session("b", Use(600, 2, false, "Mail"), SessionState.Idle), none = Session("c", null);
        ChromeGroup shop = Group("g1", GroupState.Working, "Shop", "New Tab"), mail = Group("g2", GroupState.Finished, "Mail", "New Tab");
        check(Linked(links, [shop, mail], a, b, none) == "a=g1 b=g2", "two sessions and their groups");
        // The pages change, the link stays.
        check(Linked(links, [Group("g1", GroupState.Working, "Other"), Group("g2", GroupState.Working, "Shop")], a, b) == "a=g1 b=g2", "a link outlives the titles it came from");
        check(Linked(links, [Group("g2", GroupState.Finished, "Mail")], a, b) == "b=g2" && Linked(links, [Group("g2", GroupState.Finished, "Mail")], a) == "", "a link ends with its group and its session");

        check(Linked(new(), [Group("g1", GroupState.Finished, "Shop"), Group("g2", GroupState.Finished, "Shop")], a) == "", "two groups with the same page: not certain");
        check(Linked(new(), [Group("g1", GroupState.Finished, "Shop")], Session("a", Use(900, 0, false, "Shop"), SessionState.Idle), Session("b", Use(800, 0, false, "Shop"), SessionState.Idle)) == "", "two sessions with the same page: not certain");
        check(Linked(new(), [Group("g1", GroupState.Working, "Shop")], Session("a", Use(900, 0, false, "Shop"), SessionState.Idle), Session("b", Use(3, 0, false, "Shop"))) == "b=g1", "in a busy group, the session that uses Chrome now comes first");
        check(Linked(new(), [Group("g1", GroupState.Working, "New Tab")], Session("a", Use(3, 0, true, "New Tab")), b) == "a=g1", "without a telling title: the only busy group and the only session using Chrome");
        check(Linked(new(), [Group("g1", GroupState.Finished, "New Tab")], Session("a", Use(3, 0, true, "New Tab"))) == "", "but not a group in which nothing happens");
        check(Linked(new(), [Group("g1", GroupState.Working, "New Tab")], Session("a", Use(3, 0, true)), Session("b", Use(3, 0, true))) == "", "nor if two sessions use Chrome");

        // An agent shares the tabs of its session. After it has ended, its log is not read any more.
        links = new();
        var withAgent = Session("a", null, SessionState.Working, Agent("x", Use(2, 5, true, "Shop")));
        check(Linked(links, [shop], withAgent) == "a=g1" && Linked(links, [shop], Session("a", null)) == "a=g1", "the group of an agent is its session's, and stays so");
        // Claude opened a new group; the old one was left behind.
        links = new();
        Linked(links, [shop], a);
        var moved = Session("a", Use(1, 9, true, "News"));
        check(Linked(links, [shop, Group("g3", GroupState.Working, "News")], moved) == "a=g3", "a new group takes the place of the old one");
    }

    // What the icons of sessions and agents say.
    private static void TestSigns(Action<bool, string> check)
    {
        BrowserLook With(GroupState state) => new([Group("g", state, "Shop")], new Dictionary<string, ChromeGroup> { ["a"] = Group("g", state, "Shop") });
        AgentInfo busy = Agent("x", Use(5, 0, true, "Shop")), before = Agent("y", Use(30, 0, false, "Shop")), old = Agent("z", Use(90, 0, false, "Shop")), ended = Agent("e", Use(5, 0, false), AgentState.Finished);
        var s = Session("a", Use(500, 0, false, "Shop"), SessionState.Working, busy, before, old, ended);
        var idle = Session("a", Use(500, 0, false, "Shop"), SessionState.Idle);
        check(With(GroupState.Working).SignOf(s, Now) == BrowserSign.Working && With(GroupState.NeedsYou).SignOf(s, Now) == BrowserSign.NeedsYou && With(GroupState.Finished).SignOf(s, Now) == BrowserSign.Open, "a session shows what Chrome says");
        check(With(GroupState.Working).SignOf(idle, Now) == BrowserSign.Open, "an hourglass left behind by an interrupted session");
        check(BrowserLook.Empty.SignOf(s, Now) == BrowserSign.Working && BrowserLook.Empty.SignOf(idle, Now) == BrowserSign.None, "without a known group, the logs decide");
        string Signs(GroupState state) => string.Join(" ", s.Agents.Select(a => With(state).SignOf(s, a, Now)));
        check(Signs(GroupState.Working) == "Working Working None None", "agents that use Chrome: " + Signs(GroupState.Working));
        check(Signs(GroupState.NeedsYou) == "NeedsYou Working None None", "permission concerns the agent that waits: " + Signs(GroupState.NeedsYou));
        check(!With(GroupState.Working).ShowsTheSameAs(With(GroupState.NeedsYou)) && With(GroupState.Open).ShowsTheSameAs(With(GroupState.Open)), "only changes that show count");
        ChromeGroup g1 = Group("g1", GroupState.Open), g2 = Group("g2", GroupState.Open), g3 = Group("g3", GroupState.Open);
        var look = new BrowserLook([g1, g2, g3], new Dictionary<string, ChromeGroup> { ["a"] = g1 });
        check(look.CandidatesFor("a").Single() == g1 && look.CandidatesFor("b").SequenceEqual([g2, g3]), "the groups to choose from leave out those of others");
    }

    // Chrome is looked at only if there is a reason.
    private static void TestPause(Action<bool, string> check)
    {
        SessionInfo without = Session("a", null), now = Session("b", Use(5, 0, false, "x")), earlier = Session("c", Use(900, 0, false, "x"), SessionState.Idle);
        check(BrowserWatch.PauseFor([without], true, false, Now) == null && BrowserWatch.PauseFor([now], false, false, Now) == null, "no look without a session that uses Chrome, or while nothing is open");
        check(BrowserWatch.PauseFor([without, now], true, false, Now) == BrowserWatch.Often && BrowserWatch.PauseFor([earlier], true, false, Now) == BrowserWatch.Rarely, "often while Chrome is in use, else rarely");
        check(BrowserWatch.PauseFor([now], false, true, Now) == BrowserWatch.Rarely && BrowserWatch.PauseFor([earlier], false, true, Now) == null, "behind the strip rarely, or not at all");
    }

    // "-- browser": shows what is found in the real Chrome on this PC, without titles of pages, and how long looking takes. It only reads.
    public static void ShowLive()
    {
        var sessions = new ClaudeReader(ClaudeReader.DefaultFolder, new TerminalLocator().Find).Read().Sessions;
        var (chrome, links, names) = (new ChromeTabs(), new BrowserLinks(), sessions.Select(s => s.Name).ToHashSet());
        for (int i = 0; i < 6; i++)
        {
            var clock = Stopwatch.StartNew();
            var look = links.Link(chrome.Look(names), sessions, DateTime.UtcNow);
            Console.WriteLine($"Look {i + 1}: {clock.Elapsed.TotalMilliseconds:0.0} ms, groups: {string.Join(", ", look.Groups.Select(g => $"{g.State} with {g.Tabs.Count} tab(s)"))}");
            if (i == 5)
                foreach (var s in sessions)
                    Console.WriteLine($"  {s.StatusText}, last used Chrome: {(s.LatestBrowserUse is { } use ? $"{(DateTime.UtcNow - use.AtUtc).TotalSeconds:0} s ago, {use.Tabs.Count} tab(s)" : "never")}, group known: {look.OfSession.ContainsKey(s.SessionId)}, icon: {look.SignOf(s, DateTime.UtcNow)}, agents: {string.Join(" ", s.Agents.Where(a => a.State == AgentState.Running).Select(a => look.SignOf(s, a, DateTime.UtcNow)))}");
            Thread.Sleep(300);
        }
    }

    // "-- chrome <process number>": tries looking and clicking with a Chrome that was started only for this test. Each line of
    // input is a command: "look", or "show <number of the group> <title>". The answers go to the script that started it.
    public static void Drive(int pid)
    {
        var chrome = new ChromeTabs(p => p == pid);
        IReadOnlyList<ChromeGroup> groups = [];
        while (Console.ReadLine() is { } line)
        {
            var words = line.Split(' ', 3);
            var clock = Stopwatch.StartNew();
            if (words[0] == "look")
            {
                groups = chrome.Look(NoNames);
                Console.WriteLine(JsonSerializer.Serialize(new { ms = clock.ElapsedMilliseconds, groups = groups.Select(g => new { g.Id, State = g.State.ToString(), g.Tabs }) }));
            }
            else Console.WriteLine(JsonSerializer.Serialize(new { ok = ChromeTabs.Show(groups[int.Parse(words[1])], words.Length > 2 ? words[2] : "", NoNames), ms = clock.ElapsedMilliseconds }));
        }
    }
}
