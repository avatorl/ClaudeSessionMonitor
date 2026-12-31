// Watches Claude's tabs in Chrome on a thread of its own, slowly and with low priority. However long Chrome takes to answer, the
// list of sessions never waits for it: it shows the latest result, and is told when there is a new one.
using System.Diagnostics;

namespace VitalSignsStrip.Core;

// "changed" is called after a look that found something new to show, and "failed" after an unexpected error; both on the
// watching thread.
public sealed class BrowserWatch(Action changed, Action<Exception> failed)
{
    // How often to look: often while Claude uses Chrome and the list is open, rarely otherwise.
    public static readonly TimeSpan Often = TimeSpan.FromSeconds(2), Rarely = TimeSpan.FromSeconds(15);
    // After a look that took long, the pause is at least this many times as long, so that a slow Chrome is not kept busy.
    private const int PauseFactor = 20;

    private readonly ChromeTabs _chrome = new();
    private readonly BrowserLinks _links = new();
    // Wakes the thread when it should look sooner than planned.
    private readonly AutoResetEvent _wake = new(false);
    private Thread? _thread;
    // Handed over between the threads: the sessions to look for with the pause between two looks, and the latest result. Each is
    // replaced as a whole and never changed.
    private volatile Job _job = new([], null);
    private volatile BrowserLook _latest = BrowserLook.Empty;
    private sealed record Job(IReadOnlyList<SessionInfo> Sessions, TimeSpan? Pause);

    public BrowserLook Latest => _latest;

    // Tells the watch about the newest look at the sessions. This returns at once.
    public void Update(IReadOnlyList<SessionInfo> sessions, bool listIsOpen, bool stripIsOpen)
    {
        var before = _job.Pause;
        var pause = PauseFor(sessions, listIsOpen, stripIsOpen, DateTime.UtcNow);
        _job = new(sessions, pause);
        if (pause == null || before <= pause) return;
        // The thread only starts once a session uses Chrome, so without Claude in Chrome there is none.
        if (_thread == null)
        {
            _thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Chrome tabs" };
            _thread.Start();
        }
        else _wake.Set();
    }

    // How long to wait between two looks, or nothing if there is no reason to look at Chrome at all: no session has used it, or
    // nobody can see the result. Behind the strip, a look now and then is enough to learn which group belongs to which session.
    public static TimeSpan? PauseFor(IReadOnlyList<SessionInfo> sessions, bool listIsOpen, bool stripIsOpen, DateTime nowUtc)
    {
        if (!listIsOpen && !stripIsOpen || sessions.All(s => s.LatestBrowserUse == null)) return null;
        bool inUse = sessions.Any(s => s.LatestBrowserUse?.IsRecent(nowUtc, BrowserLook.IsWorking(s)) == true);
        return listIsOpen && inUse ? Often : listIsOpen || inUse ? Rarely : null;
    }

    // The thread: look, wait, look again, until the app ends.
    private void Run()
    {
        while (true)
        {
            var job = _job;
            var pause = job.Pause ?? Timeout.InfiniteTimeSpan;
            if (job.Pause != null)
            {
                long started = Stopwatch.GetTimestamp();
                try
                {
                    var groups = _chrome.Look(job.Sessions.Select(s => s.Name).ToHashSet());
                    var look = _links.Link(groups, job.Sessions, DateTime.UtcNow);
                    bool same = look.ShowsTheSameAs(_latest);
                    _latest = look;
                    if (!same) changed();
                }
                // One failed look has no consequences; the next one starts afresh.
                catch (Exception e) { failed(e); }
                var least = Stopwatch.GetElapsedTime(started) * PauseFactor;
                if (least > pause) pause = least;
            }
            _wake.WaitOne(pause);
        }
    }
}
