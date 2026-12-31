// What a session or an agent does in Chrome, which of Chrome's tab groups belongs to which session, and what the list shows
// of it. Nothing here asks Chrome or Windows for anything: ChromeTabs.cs does that.
namespace VitalSignsStrip.Core;

// The latest use of Chrome according to a log. TabId is the tab of the last step, Tabs has the titles of all tabs Claude has
// there, and GroupNumber is the extension's own number for their group (0 if it is not known). IsRunning is true while a step
// has not returned yet, for example because it waits for the user's permission.
public sealed record BrowserUse(DateTime AtUtc, bool IsRunning, long TabId, long GroupNumber, IReadOnlyDictionary<long, string> Tabs)
{
    public static readonly BrowserUse None = new(DateTime.MinValue, false, 0, 0, new Dictionary<long, string>());

    // A single step often takes only a moment. The browser counts as in use for this long after it, so that the icon doesn't flicker.
    private static readonly TimeSpan StaysFor = TimeSpan.FromMinutes(1);

    // The title of the tab that was used last, or an empty text.
    public string Title => Tabs.GetValueOrDefault(TabId) ?? "";

    // Whether Chrome is in use now. A step that never returned only counts while somebody is still working.
    public bool IsRecent(DateTime nowUtc, bool working) => nowUtc - AtUtc < StaysFor || IsRunning && working;
}

// What the extension says about a group of tabs, with a sign in front of its name: an hourglass, a bell, a tick or nothing.
public enum GroupState { Open, Working, NeedsYou, Finished }

// One group of tabs in Chrome that belongs to Claude. Id is Windows' number for its heading, which stays the same while the
// group is open. Tabs are the titles of its pages. Chrome can add a word or two behind one.
public sealed record ChromeGroup(string Id, IntPtr Window, GroupState State, IReadOnlyList<string> Tabs);

// What the icon in a line of the list says. "Open" means that Claude's tabs are there, but nothing happens in them.
public enum BrowserSign { None, Open, Working, NeedsYou }

// Everything known about Chrome after one look: Claude's groups, and which one belongs to which session (by its id).
public sealed record BrowserLook(IReadOnlyList<ChromeGroup> Groups, IReadOnlyDictionary<string, ChromeGroup> OfSession)
{
    public static readonly BrowserLook Empty = new([], new Dictionary<string, ChromeGroup>());

    // Whether something differs that the list shows.
    public bool ShowsTheSameAs(BrowserLook other) =>
        OfSession.Count == other.OfSession.Count
        && OfSession.All(s => other.OfSession.TryGetValue(s.Key, out var group) && group.Id == s.Value.Id && group.State == s.Value.State);

    // The groups that may be this session's: its own, or else all that are not known to belong to another one.
    public IReadOnlyList<ChromeGroup> CandidatesFor(string sessionId)
    {
        if (OfSession.TryGetValue(sessionId, out var own)) return [own];
        var taken = OfSession.Values.Select(g => g.Id).ToHashSet();
        return Groups.Where(g => !taken.Contains(g.Id)).ToList();
    }

    // The icon of a session. Chrome's own word counts; the log only helps out if the session's group is not known.
    public BrowserSign SignOf(SessionInfo session, DateTime nowUtc)
    {
        bool working = IsWorking(session);
        if (!OfSession.TryGetValue(session.SessionId, out var group))
            return session.LatestBrowserUse?.IsRecent(nowUtc, working) == true ? BrowserSign.Working : BrowserSign.None;
        return group.State switch
        {
            GroupState.NeedsYou => BrowserSign.NeedsYou,
            // The hourglass can stay behind when a session is interrupted.
            GroupState.Working when working => BrowserSign.Working,
            _ => BrowserSign.Open,
        };
    }

    // The icon of an agent. The group belongs to the whole session, so only the agent's own log tells whether it is this one
    // that uses Chrome. If Chrome waits for the user, that concerns the agents with an unfinished step.
    public BrowserSign SignOf(SessionInfo session, AgentInfo agent, DateTime nowUtc)
    {
        if (agent.State != AgentState.Running || agent.Browser?.IsRecent(nowUtc, working: true) != true) return BrowserSign.None;
        return agent.Browser.IsRunning && OfSession.GetValueOrDefault(session.SessionId)?.State == GroupState.NeedsYou ? BrowserSign.NeedsYou : BrowserSign.Working;
    }

    // Whether the session or one of its agents is at work, also if it waits for an answer.
    public static bool IsWorking(SessionInfo session) =>
        session.State is SessionState.Working or SessionState.NeedsYou || session.Agents.Any(a => a.State == AgentState.Running);
}

// Finds out which session a group of tabs belongs to. Chrome only shows names such as "Claude", the same for every session, so
// the titles of the tabs decide: the logs have them, too. Once found, the answer is kept for as long as the group is open,
// because the pages in it change all the time.
public sealed class BrowserLinks
{
    // Id of a group -> its session, with the extension's number for the group and the time of the use this comes from.
    private readonly Dictionary<string, (string Session, long Number, DateTime AtUtc)> _known = [];

    // Links the groups that are open now with the sessions that are running now.
    public BrowserLook Link(IReadOnlyList<ChromeGroup> groups, IReadOnlyList<SessionInfo> sessions, DateTime nowUtc)
    {
        var uses = sessions.ToDictionary(s => s.SessionId, s => s.LatestBrowserUse);
        foreach (string id in _known.Keys.ToList())
        {
            var (session, number, at) = _known[id];
            // The group was closed or the session has ended.
            if (groups.All(g => g.Id != id) || !uses.TryGetValue(session, out var use)) _known.Remove(id);
            else if (use == null || use.AtUtc <= at) continue;
            // The session has a new group, so this one is only left over.
            else if (number != 0 && use.GroupNumber != 0 && use.GroupNumber != number) _known.Remove(id);
            else _known[id] = (session, use.GroupNumber != 0 ? use.GroupNumber : number, use.AtUtc);
        }

        var openGroups = groups.Where(g => !_known.ContainsKey(g.Id)).ToList();
        var linked = _known.Values.Select(k => k.Session).ToHashSet();
        var openSessions = sessions.Where(s => uses[s.SessionId] != null && !linked.Contains(s.SessionId)).ToList();
        bool InUse(SessionInfo s) => uses[s.SessionId]!.IsRecent(nowUtc, BrowserLook.IsWorking(s));
        static bool IsBusy(ChromeGroup g) => g.State is GroupState.Working or GroupState.NeedsYou;

        // How well the two fit: the number of titles they share. If Claude is busy in the group, a session that uses Chrome
        // right now comes before all that only had the same page open at some time.
        int Fit(ChromeGroup g, SessionInfo s)
        {
            int shared = uses[s.SessionId]!.Tabs.Values.Distinct().Count(title => IsTelling(title) && g.Tabs.Any(tab => tab.StartsWith(title, StringComparison.Ordinal)));
            return shared == 0 ? 0 : shared + (IsBusy(g) && InUse(s) ? 1000 : 0);
        }
        var pairs = (from g in openGroups from s in openSessions let fit = Fit(g, s) where fit > 0 select (Group: g, Session: s, Fit: fit)).ToList();
        var found = pairs.Where(p => pairs.All(o => o == p || o.Group != p.Group && o.Session != p.Session || o.Fit < p.Fit)).ToList();

        // Without a title to go by, such as in an empty new tab: if Claude is busy in only one group left and only one session
        // left uses Chrome right now, the two belong together.
        var busy = openGroups.Where(g => IsBusy(g) && found.All(f => f.Group != g)).ToList();
        var active = openSessions.Where(s => InUse(s) && found.All(f => f.Session != s)).ToList();
        if (busy.Count == 1 && active.Count == 1 && !pairs.Any(p => p.Group == busy[0] || p.Session == active[0])) found.Add((busy[0], active[0], 1));

        foreach (var (group, session, _) in found) _known[group.Id] = (session.SessionId, uses[session.SessionId]!.GroupNumber, uses[session.SessionId]!.AtUtc);
        // A session has one group at a time. If two are remembered, the one used later is right.
        var result = new Dictionary<string, ChromeGroup>();
        foreach (var known in _known.OrderBy(k => k.Value.AtUtc)) result[known.Value.Session] = groups.First(g => g.Id == known.Key);
        return new(groups, result);
    }

    // Whether a title can tell sessions apart. An empty new tab looks the same in all of them.
    private static bool IsTelling(string title) => title.Length > 0 && title is not ("New Tab" or "Untitled" or "about:blank");
}
