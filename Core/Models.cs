// The plain facts the monitor collects: what a session is, what a subagent is, and what state each is in.
namespace VitalSignsStrip.Core;

// What a session is doing. "Stopped" means an error or a usage limit ended its work. "Other" covers a session that has only
// just started, and any status a future Claude Code version may add.
public enum SessionState { Working, NeedsYou, Stopped, Idle, Other }

// What a subagent is doing. "Quiet" means it never reported finishing, but its log has not moved for a long time.
// "Failed" means an error or a usage limit ended it; "Stopped" means the user or a restart did.
public enum AgentState { Running, Quiet, Failed, Stopped, Finished }

// An error that ended a session's or subagent's work. Title is a few words, Advice says what the user can do.
// ResetsUtc is only filled for usage limits: the moment Claude can be used again.
public sealed record StopError(string Title, string Advice, DateTime AtUtc, DateTime? ResetsUtc)
{
    public bool LimitIsOver => ResetsUtc <= DateTime.UtcNow;
}

// One subagent (a helper that a session started for part of its work).
public sealed record AgentInfo(
    string Id, string? ParentId, string Type, string Description, string Model,
    AgentState State, string Activity, DateTime StartedUtc, DateTime LastActivityUtc, int Depth, BrowserUse? Browser = null)
{
    // Whether the agent still belongs in the list. One that has ended (finished, stopped or failed) stays for a while
    // after its last activity; all others always stay.
    public bool IsRecent(DateTime nowUtc, TimeSpan keepEnded) =>
        State is AgentState.Running or AgentState.Quiet || nowUtc - LastActivityUtc < keepEnded;
}

// Where a session runs. "Other" covers editors, scripts, and anything a future Claude Code version may add.
public enum SessionHost { Terminal, Desktop, Other }

// One running Claude Code session. TerminalWindow is zero when it does not run in Windows Terminal.
// StartedBy is Claude Code's own word for the program that started the session, and DesktopId is the number by which the
// desktop app knows it. Both can be empty. JobId is only filled for a background session: one that Claude Code runs by
// itself (after /fork, for example), so that it has no terminal window of its own and a terminal only displays it.
public sealed record SessionInfo(
    int Pid, string SessionId, string Name, string Folder, SessionState State, string StatusText,
    string Activity, DateTime StartedUtc, DateTime StatusSinceUtc, IntPtr TerminalWindow,
    IReadOnlyList<AgentInfo> Agents, StopError? Error = null, string StartedBy = "", string DesktopId = "", string JobId = "", BrowserUse? Browser = null)
{
    // The latest use of Chrome by the session itself or one of its agents. They share their tabs there.
    public BrowserUse? LatestBrowserUse => Agents.Select(a => a.Browser).Append(Browser).MaxBy(b => b?.AtUtc ?? DateTime.MinValue);

    // Older versions of Claude Code don't say what started a session. Then a terminal window is proof enough.
    public SessionHost Host =>
        StartedBy == DesktopApp.StartedBy ? SessionHost.Desktop
        : StartedBy == "cli" || TerminalWindow != IntPtr.Zero ? SessionHost.Terminal
        : SessionHost.Other;

    // The folder as the list shows it. If the user chose none, the desktop app and VS Code's own chat make one up, with a long
    // technical path that the user would not recognise.
    public string FolderLabel =>
        Host == SessionHost.Desktop && DesktopApp.IsOwnFolder(Folder) || Host == SessionHost.Other && IsCopilotChat(Folder) ? "No folder" : Folder;

    // Whether this is one of the folders that VS Code's own chat makes: <user folder>\.copilot\chats\<number>.
    private static bool IsCopilotChat(string folder) => folder.Replace('\\', '/').Contains("/.copilot/chats/", StringComparison.OrdinalIgnoreCase);
}

// Everything seen in one look at the PC. Problem is a plain-language message when something could not be read.
public sealed record Snapshot(IReadOnlyList<SessionInfo> Sessions, string? Problem)
{
    public static readonly Snapshot Empty = new([], null);

    public Totals Totals { get; } = Totals.Of(Sessions);
}

// How many sessions are in each state, and how many subagents are running.
public readonly record struct Totals(int NeedsYou, int Stopped, int Working, int Idle, int Agents)
{
    // Counts the sessions of one look.
    public static Totals Of(IReadOnlyList<SessionInfo> sessions)
    {
        int needsYou = sessions.Count(s => s.State == SessionState.NeedsYou);
        int stopped = sessions.Count(s => s.State == SessionState.Stopped);
        int working = sessions.Count(s => s.State == SessionState.Working);
        int agents = sessions.Sum(s => s.Agents.Count(a => a.State == AgentState.Running));
        // Sessions with an unknown status count as idle, so the numbers always add up to all sessions.
        return new(needsYou, stopped, working, sessions.Count - needsYou - stopped - working, agents);
    }
}
