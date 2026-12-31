// One line in the window's list: a session, one of its subagents, or the note about agents that are not listed any more.
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using VitalSignsStrip.Core;

namespace VitalSignsStrip;

public sealed class Row(string key) : INotifyPropertyChanged
{
    // Identifies the row between updates, so it changes in place instead of flickering.
    public string Key { get; } = key;
    public SessionInfo Session { get; private set; } = null!;

    public bool IsSession { get; private set; }
    // The note below a session's agents. It has only a text, without a dot, a state or a time.
    public bool IsNote { get; private set; }
    public Visibility DotVisibility => IsNote ? Visibility.Hidden : Visibility.Visible;
    public string Title { get; private set; } = "";
    public string Detail { get; private set; } = "";
    public string Status { get; private set; } = "";
    public string Time { get; private set; } = "";
    public string Tip { get; private set; } = "";
    public string Spoken => IsNote ? Title : $"{Title}, {(IsSession ? HostName + ", " : "")}{(_tabColour is { } colour ? $"{colour.Name} tab, " : "")}{Status}, {(Browser == BrowserSign.None ? "" : BrowserText + ", ")}{Time}, {Detail}";

    // The sign that tells where a session runs, from Windows' own icon font. Agents have none.
    public string HostIcon { get; private set; } = "";
    public string HostName { get; private set; } = "";
    public Visibility HostVisibility => IsSession ? Visibility.Visible : Visibility.Collapsed;
    // The room around the sign. In the icon font, all signs but that of the desktop app have an empty edge of about 1, so that one
    // gets 1 more at the left. All of them then look equally far from the dot, and all names begin at the same place.
    public Thickness HostMargin => Session.Host == SessionHost.Desktop ? new(5, 0, 9, 0) : new(4, 0, 10, 0);

    // The colour of the session's terminal tab, in which the sign of a terminal is drawn. It is empty if the tab has no colour; the
    // sign then looks like those of the other sessions.
    private TabColour? _tabColour;
    private bool _tabInkIsForDark;
    public Brush? TabInk { get; private set; }
    public bool HasTabColour => TabInk != null;

    // The globe: Claude has tabs open in Chrome or works there. Its colours are those of the dots, and orange blinks like the dot.
    public BrowserSign Browser { get; private set; }
    // The use of Chrome that a click on the globe leads to: an agent's own, or the latest in the whole session.
    public BrowserUse? BrowserUse { get; private set; }
    public Visibility BrowserVisibility => Browser == BrowserSign.None ? Visibility.Collapsed : Visibility.Visible;
    public bool BrowserNeedsYou => Browser == BrowserSign.NeedsYou;
    public Brush BrowserInk => Theme.Ink(Browser switch
    {
        BrowserSign.NeedsYou => Tone.NeedsYou,
        BrowserSign.Working => IsSession ? Tone.Working : Tone.Agent,
        _ => Tone.Idle,
    });
    public string BrowserTip => BrowserText + ". Click to go to its tab (or press B while this line is chosen)";
    private string BrowserText => Browser switch
    {
        BrowserSign.NeedsYou => "Claude needs your permission in Chrome",
        BrowserSign.Working => IsSession ? "Claude is using Chrome" : "This agent is using Chrome",
        _ => "Claude has a tab open in Chrome",
    };

    public Brush Dot { get; private set; } = Theme.Dot(Tone.Idle);
    public Brush Ink { get; private set; } = Theme.Ink(Tone.Idle);

    public bool NeedsYou => IsSession && Session.State == SessionState.NeedsYou;

    // The key that switches to this session ("1" to "9", then "0"), or nothing for agents and later sessions.
    public string Number { get; private set; } = "";
    public Visibility NumberVisibility => Number == "" ? Visibility.Collapsed : Visibility.Visible;
    public Thickness Indent { get; private set; }
    public Visibility DetailVisibility => Detail == "" ? Visibility.Collapsed : Visibility.Visible;

    public event PropertyChangedEventHandler? PropertyChanged;

    // Fills the row with a session's current state.
    public void Show(SessionInfo s, string number, BrowserSign browser, TabColour? tabColour)
    {
        Session = s;
        IsSession = true;
        // Other signs don't stand for a terminal tab.
        if (s.Host != SessionHost.Terminal) tabColour = null;
        // The ink also depends on whether the window is dark or light.
        if (tabColour != _tabColour || _tabInkIsForDark != Theme.IsDark)
            (_tabColour, _tabInkIsForDark, TabInk) = (tabColour, Theme.IsDark, tabColour is { } c ? Theme.TabInk(c) : null);
        (Browser, BrowserUse) = (browser, s.LatestBrowserUse);
        Number = number;
        Title = s.Name;
        Status = s.StatusText;
        Time = Ago(DateTime.UtcNow - s.StatusSinceUtc);
        Colour(s.State switch { SessionState.Working => Tone.Working, SessionState.NeedsYou => Tone.NeedsYou, SessionState.Stopped => Tone.Stopped, _ => Tone.Idle });
        // A prompt sign, a window or a pair of brackets.
        (HostIcon, HostName) = s.Host switch
        {
            SessionHost.Terminal => ("\uE756", "Terminal session"),
            SessionHost.Desktop => ("\uE7F4", "Claude desktop app session"),
            _ => ("\uE943", "Session of another program"),
        };
        var parts = new List<string> { s.FolderLabel };
        if (s.Activity != "") parts.Add(s.Activity);
        Detail = string.Join("  ·  ", parts);
        string orPress = number != "" ? $" (or press {number})" : "";
        Tip = $"{s.Name}\n{s.Folder}\nStarted {s.StartedUtc.ToLocalTime():g}  ·  process {s.Pid}\n{HostName}{(tabColour is { } own ? $", {own.Name} tab" : "")}. " +
              (s.Host == SessionHost.Desktop ? "Click to open it in the Claude desktop app" + orPress
               : s.TerminalWindow != IntPtr.Zero ? "Click to go to its terminal tab" + orPress
               : s.JobId != "" ? "Runs in the background. Click to show it in a terminal" + orPress
               : "Not running in a Windows Terminal window");
        Indent = new Thickness(0, 6, 0, 0);
        Changed();
    }

    // Fills the row with a subagent's current state.
    public void Show(SessionInfo s, AgentInfo a, BrowserSign browser)
    {
        Session = s;
        (Browser, BrowserUse) = (browser, a.Browser);
        Title = a.Description != "" ? a.Description : a.Type;
        Detail = a.Activity != "" ? $"{a.Type}  ·  {a.Activity}" : a.Type;
        // Running agents show how long they have worked; the others show how long ago they were last active.
        (Status, var tone, Time) = a.State switch
        {
            AgentState.Running => ("Running", Tone.Agent, Ago(DateTime.UtcNow - a.StartedUtc)),
            AgentState.Quiet => ("No activity", Tone.Idle, Ago(DateTime.UtcNow - a.LastActivityUtc)),
            AgentState.Failed => ("Stopped by error", Tone.Stopped, Ago(DateTime.UtcNow - a.LastActivityUtc) + " ago"),
            AgentState.Stopped => ("Stopped", Tone.Faded, Ago(DateTime.UtcNow - a.LastActivityUtc) + " ago"),
            _ => ("Finished", Tone.Faded, Ago(DateTime.UtcNow - a.LastActivityUtc) + " ago"),
        };
        Colour(tone);
        Tip = $"{Title}\n{a.Type}{(a.Model != "" ? $"  ·  {a.Model}" : "")}\nStarted {a.StartedUtc.ToLocalTime():g}\n" +
              $"Last activity {a.LastActivityUtc.ToLocalTime():g}";
        Indent = AgentIndent(a.Depth);
        Changed();
    }

    // Fills the row with the note about agents that ended too long ago to be listed. "afterOthers" says that some agents of the
    // session are listed above it, and "minutes" is how long they stay.
    public void ShowEnded(SessionInfo s, IReadOnlyCollection<AgentInfo> gone, bool afterOthers, int minutes)
    {
        Session = s;
        IsNote = true;
        // Some may have been stopped or failed, and those have not finished.
        string how = gone.All(a => a.State == AgentState.Finished) ? "finished" : "ended";
        Title = $"{(afterOthers ? "and " : "")}{gone.Count} {(afterOthers ? "more " : "")}{(gone.Count == 1 ? "agent" : "agents")} already {how}";
        Tip = $"Agents leave the list {(minutes == 0 ? "as soon as they end" : minutes == 1 ? "a minute after they end" : $"{minutes} minutes after they end")}.\nTo keep them longer or without a limit, change \"Keep ended agents\" in the settings.";
        // In line with the agents that the session started itself.
        Indent = AgentIndent(1);
        Changed();
    }

    // Each agent stands further to the right than the one that started it, up to five levels.
    private static Thickness AgentIndent(int depth) => new(56 + 28 * Math.Min(depth, 5), 0, 0, 0);

    // Redraws the row, but only if something visible differs from last time. This keeps processor use low.
    // An empty name tells the window that every value may have changed.
    private void Changed()
    {
        var now = (Title, Detail, Status, Time, Tip, Number, HostIcon, Dot, Ink, Indent, Browser, TabInk);
        if (now.Equals(_shown)) return;
        _shown = now;
        PropertyChanged?.Invoke(this, new(string.Empty));
    }
    // The values that are on the screen now.
    private (string, string, string, string, string, string, string, Brush, Brush, Thickness, BrowserSign, Brush?) _shown;

    // Writes a length of time in its largest useful units, such as "48s", "3m" or "2h 5m".
    public static string Ago(TimeSpan t) =>
        t.TotalSeconds < 1 ? "0s" : t.TotalMinutes < 1 ? $"{t.Seconds}s" : t.TotalHours < 1 ? $"{t.Minutes}m"
        : t.TotalDays < 1 ? $"{t.Hours}h {t.Minutes}m" : $"{(int)t.TotalDays}d {t.Hours}h";

    // Chooses the colours of the dot and the status text.
    private void Colour(Tone tone) => (Dot, Ink) = (Theme.Dot(tone), Theme.Ink(tone));
}
