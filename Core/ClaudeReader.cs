// Reads Claude Code's own files to find the running sessions and their subagents. It never writes anything.
//   <claude folder>\sessions\<process id>.json                          one per running session
//   <claude folder>\projects\<project>\<session id>.jsonl               the session's conversation log
//   <claude folder>\projects\<project>\<session id>\subagents\agent-*   a small .meta.json and a log per subagent
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace VitalSignsStrip.Core;

// "findTerminals" receives the process numbers of all sessions and returns the terminal window of each one it can find.
public sealed class ClaudeReader(string claudeFolder, Func<IReadOnlyList<int>, IReadOnlyDictionary<int, IntPtr>> findTerminals)
{
    // An unfinished subagent whose log has not changed for this long is shown as "quiet" instead of "running".
    // Claude's foreground commands may take up to 10 minutes without logging anything, hence the longer limit.
    private static readonly TimeSpan QuietAfter = TimeSpan.FromMinutes(15);

    // A file that cannot be read this many times in a row is worth telling the user about.
    private const int FailuresBeforeWarning = 5;

    // Things remembered between looks, so unchanged files are not read again. The first three are found by a file's path:
    // the logs being followed, the descriptions of subagents, and how finished subagents ended.
    private readonly Dictionary<string, LogTail> _tails = [];
    private readonly Dictionary<string, (DateTime Written, AgentMeta Meta)> _metas = [];
    private readonly Dictionary<string, (DateTime LogWritten, StopError? Error)> _ended = [];
    // Session id -> the project folder that holds its log, or when to look for that folder again.
    private readonly Dictionary<string, string> _projectOf = [];
    private readonly Dictionary<string, Moment> _searchAgainAt = [];
    // Session file -> what it said when it could last be read, and how often reading has failed since.
    private readonly Dictionary<string, (SessionInfo? Session, int Failures)> _lastGood = [];

    // Looks at files in subfolders too, and passes over folders that may not be opened.
    private static readonly EnumerationOptions IncludeSubfolders = new() { RecurseSubdirectories = true, IgnoreInaccessible = true };

    // The endings of a subagent's two files: its description and its log.
    private const string MetaEnding = ".meta.json", LogEnding = ".jsonl";

    // What a subagent's description file says.
    private sealed record AgentMeta(string Type, string Description, string Model, string? ParentId, int Depth, bool Finished);

    // Claude Code's folder: the user's own choice if CLAUDE_CONFIG_DIR is set, otherwise ".claude" in the user profile.
    public static string DefaultFolder =>
        Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");

    // Takes one look at everything and returns the result.
    public Snapshot Read()
    {
        string folder = Path.Combine(claudeFolder, "sessions");
        if (!Directory.Exists(folder))
            return new([], $"No Claude Code session information was found in {folder}. Start Claude Code once, or update it if it is an old version.");

        var sessions = new List<SessionInfo>();
        var files = Directory.GetFiles(folder, "*.json");
        int unreadable = 0;
        foreach (string file in files)
        {
            SessionInfo? session;
            try
            {
                session = ReadSession(file);
                _lastGood[file] = (session, 0);
            }
            // Usually the file is just being rewritten, so show what was known a second ago instead of letting the
            // session flicker away. Any kind of error is caught, so one odd file can never hide the other sessions.
            catch (Exception)
            {
                var (known, failures) = _lastGood.GetValueOrDefault(file);
                _lastGood[file] = (known, failures + 1);
                session = known != null && IsRunning(known.Pid, null) ? known : null;
                // A damaged file that an ended session left behind is not worth a warning. Its name is the process number.
                bool leftover = session == null && int.TryParse(Path.GetFileNameWithoutExtension(file), out int pid) && !IsRunning(pid, null);
                if (failures + 1 >= FailuresBeforeWarning && !leftover) unreadable++;
            }
            if (session != null) sessions.Add(session);
        }

        Forget(sessions, files);
        var windows = findTerminals(sessions.ConvertAll(s => s.Pid));
        return new(sessions.OrderBy(s => s.StartedUtc).Select(s => s with { TerminalWindow = windows.GetValueOrDefault(s.Pid) }).ToList(),
            unreadable == 0 ? null : $"The information about {(unreadable == 1 ? "one session" : $"{unreadable} sessions")} can't be read, so the list may be incomplete. Trying again every second.");
    }

    // Reads one session file. Returns nothing if that session is no longer running.
    private SessionInfo? ReadSession(string file)
    {
        using var doc = JsonDocument.Parse(ReadOnlyFile.ReadText(file));
        var root = doc.RootElement;
        int pid = (int)root.Number("pid");
        string id = root.Text("sessionId");
        // The id becomes part of file paths, so one that contains a folder is refused.
        if (id == "" || id != Path.GetFileName(id) || pid <= 0 || !IsRunning(pid, root.Text("procStart"))) return null;

        string cwd = root.Text("cwd");
        var started = FromUnix(root.Number("startedAt"));
        string? project = FindProject(id);
        var tail = project == null ? null : Tail(Path.Combine(project, id + ".jsonl"), isSubagent: false);

        // Translate Claude Code's status word. An unknown word is shown as it is rather than hidden.
        string raw = root.Text("status");
        var (state, text) = raw switch
        {
            "busy" => (SessionState.Working, "Working"),
            // A list or dialog of Claude Code itself is open, such as the one of /skills. The user opened it, so nobody has to be
            // called. Only this exact reason counts: an unknown one still calls the user.
            "waiting" when root.Text("waitingFor") == "dialog open" => (SessionState.Idle, "Menu open"),
            // Claude Code also says what it is waiting for.
            "waiting" => (SessionState.NeedsYou, root.Text("waitingFor") switch
            {
                "permission prompt" => "Needs approval",
                "input needed" => "Has a question",
                _ => "Needs you",
            }),
            "idle" => (SessionState.Idle, "Idle"),
            // A session that has only just been opened has no status yet.
            "" => (SessionState.Other, "Starting"),
            _ => (SessionState.Other, raw),
        };
        if (state == SessionState.Working && tail?.AsksUser == true) (state, text) = (SessionState.NeedsYou, "Has a question");

        // Claude Code calls a session "idle" even if an error ended its work, so the log decides.
        var error = state == SessionState.Idle ? tail?.Error : null;
        if (error != null) (state, text) = (SessionState.Stopped, error.LimitIsOver ? "Limit is over" : error.Title);

        long since = root.Number("statusUpdatedAt");
        // For a session that needs approval, this is the step it wants to take.
        string activity = state is SessionState.Working or SessionState.NeedsYou ? tail?.Activity ?? "" : error != null ? Advice(error) : "";
        // A session without a name yet is called after its folder, unless the desktop app made that folder up.
        string name = root.Text("name"), startedBy = root.Text("entrypoint");
        if (name == "" && !(startedBy == DesktopApp.StartedBy && DesktopApp.IsOwnFolder(cwd))) name = Path.GetFileName(cwd.TrimEnd('\\', '/'));
        return new(pid, id, name != "" ? name : "Unnamed session",
            cwd, state, text, activity, started, since > 0 ? FromUnix(since) : started, IntPtr.Zero,
            project == null ? [] : ReadAgents(Path.Combine(project, id, "subagents"), started), error,
            startedBy, root.Text("hostSessionId"), JobId(root), tail?.Browser);
    }

    // The short number of a background session. It becomes part of a command, so anything but letters and digits is refused.
    private static string JobId(JsonElement root)
    {
        string id = root.Text("jobId");
        return root.Text("kind") == "bg" && id.All(char.IsAsciiLetterOrDigit) ? id : "";
    }

    // What to tell the user about an error. For a limit that is the time it ends, or that work can go on.
    private static string Advice(StopError error)
    {
        if (error.LimitIsOver) return "Tell Claude to continue";
        if (error.ResetsUtc is not { } resets) return error.Advice;
        var local = resets.ToLocalTime();
        // The rest of the text is English, so the names of days and months must be too.
        return "Resets " + local.ToString(local.Date == DateTime.Today ? "'at' HH:mm" : "ddd d MMM, HH:mm", CultureInfo.InvariantCulture);
    }

    // Finds the subagents of one session, including ones in subfolders, and puts each below the agent that started it.
    private List<AgentInfo> ReadAgents(string folder, DateTime sessionStarted)
    {
        var agents = new List<AgentInfo>();
        if (!Directory.Exists(folder)) return agents;

        // One pass over the folder gives the names, sizes and times of all files, so there is no need to ask for each file.
        var files = new DirectoryInfo(folder).EnumerateFiles("agent-*", IncludeSubfolders).ToDictionary(f => f.FullName);
        foreach (var meta in files.Values)
        {
            if (!meta.Name.EndsWith(MetaEnding, StringComparison.Ordinal)) continue;
            try
            {
                agents.Add(ReadAgent(meta, files.GetValueOrDefault(meta.FullName[..^MetaEnding.Length] + LogEnding), sessionStarted));
            }
            // A file caught in the middle of a change is simply read again next time.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return InTreeOrder(agents);
    }

    // Combines a subagent's description file with its log to tell what it is and what it is doing.
    private AgentInfo ReadAgent(FileInfo metaFile, FileInfo? log, DateTime sessionStarted)
    {
        var meta = ReadMeta(metaFile);

        // The times from the folder listing can lag behind for a file that is being written, so ask again if it matters.
        if (!meta.Finished) log?.Refresh();
        if (log is { Exists: false }) log = null;
        var started = log?.CreationTimeUtc ?? metaFile.LastWriteTimeUtc;
        var last = log?.LastWriteTimeUtc ?? metaFile.LastWriteTimeUtc;
        var now = DateTime.UtcNow;

        // A finished subagent can be woken up again. Then its log grows although the old "finished" mark is still there.
        // The log must be clearly newer than the mark, because both files are written at nearly the same time at the end.
        bool wokenUp = last - metaFile.LastWriteTimeUtc > TimeSpan.FromSeconds(15) && now - last < TimeSpan.FromMinutes(1);
        StopError? error = null;
        AgentState state;
        string activity = "";
        BrowserUse? browser = null;
        if (meta.Finished && !wokenUp)
        {
            // A subagent ended by an error is marked "finished" too. Only the end of its log tells the difference.
            if (log != null) error = HowItEnded(log);
            state = error != null ? AgentState.Failed : AgentState.Finished;
        }
        // Left over from before the session was restarted, so nothing can be running it any more.
        else if (last < sessionStarted) state = AgentState.Stopped;
        else
        {
            var tail = log == null ? null : Tail(log.FullName, isSubagent: true);
            error = tail?.Error;
            state = error != null ? AgentState.Failed
                : tail?.Interrupted == true ? AgentState.Stopped
                : now - last > QuietAfter ? AgentState.Quiet
                : AgentState.Running;
            if (state == AgentState.Running) (activity, browser) = (tail?.Activity ?? "", tail?.Browser);
        }
        if (error != null) activity = $"{error.Title}. {Advice(error)}";

        string id = metaFile.Name["agent-".Length..^MetaEnding.Length];
        return new(id, meta.ParentId, meta.Type, meta.Description, meta.Model, state, activity, started, last, meta.Depth, browser);
    }

    // Returns a subagent's description, reading the file only if it changed since the last time.
    private AgentMeta ReadMeta(FileInfo file)
    {
        if (_metas.TryGetValue(file.FullName, out var known) && known.Written == file.LastWriteTimeUtc) return known.Meta;
        JsonDocument text;
        try { text = JsonDocument.Parse(ReadOnlyFile.ReadText(file.FullName)); }
        // The file is just being rewritten. What was known before is better than letting the agent flicker away.
        catch (Exception e) when (known.Meta != null && e is (IOException or UnauthorizedAccessException or JsonException)) { return known.Meta!; }
        using var doc = text;
        var root = doc.RootElement;
        string parent = root.Text("parentAgentId");
        var meta = new AgentMeta(root.Text("agentType"), root.Text("description"), root.Text("model"),
            parent == "" ? null : parent, Math.Max(1, (int)root.Number("spawnDepth")), root.Flag("finished"));
        _metas[file.FullName] = (file.LastWriteTimeUtc, meta);
        return meta;
    }

    // Returns the error that ended a finished subagent, if any. There can be hundreds of finished subagents, so only
    // a small last part of each log is read, once, and the log is not followed any further.
    private StopError? HowItEnded(FileInfo log)
    {
        if (_ended.TryGetValue(log.FullName, out var known) && known.LogWritten == log.LastWriteTimeUtc) return known.Error;
        // It may have been followed while the subagent was still working.
        _tails.Remove(log.FullName);
        var end = new LogTail(log.FullName, isSubagentLog: true, firstRead: 128 * 1024);
        end.Update();
        _ended[log.FullName] = (log.LastWriteTimeUtc, end.Error);
        return end.Error;
    }

    // Sorts by start time and lists every subagent directly below its parent.
    private static List<AgentInfo> InTreeOrder(List<AgentInfo> agents)
    {
        var ids = agents.Select(a => a.Id).ToHashSet();
        var children = agents.OrderBy(a => a.StartedUtc).ToLookup(a => a.ParentId != null && ids.Contains(a.ParentId) ? a.ParentId : "");
        var result = new List<AgentInfo>(agents.Count);
        var seen = new HashSet<string>();
        void Add(string parent)
        {
            foreach (var a in children[parent])
                if (seen.Add(a.Id)) { result.Add(a); Add(a.Id); }
        }
        Add("");
        return result;
    }

    // Brings the follower of a log up to date. Returns nothing if the log does not exist.
    private LogTail? Tail(string log, bool isSubagent)
    {
        if (!_tails.TryGetValue(log, out var tail)) _tails[log] = tail = new(log, isSubagent);
        try
        {
            if (tail.Update()) return tail;
            _tails.Remove(log);
            return null;
        }
        // The log is locked at this moment. What was known a second ago is still the best answer.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return tail; }
    }

    // Finds the project folder that holds a session's log. The folder name cannot be derived reliably, so look for the file.
    private string? FindProject(string sessionId)
    {
        // Claude Code moves the log if the user changes the session's folder with /cd, so check that it is still there.
        if (_projectOf.TryGetValue(sessionId, out string? known) && File.Exists(Path.Combine(known, sessionId + ".jsonl"))) return known;
        // A new session has no log until its first prompt. Don't search all project folders every second until then.
        if (_searchAgainAt.TryGetValue(sessionId, out var again) && Moment.Now < again) return known;
        string projects = Path.Combine(claudeFolder, "projects");
        if (!Directory.Exists(projects)) return known;
        string? found = Directory.EnumerateDirectories(projects)
            .Where(p => File.Exists(Path.Combine(p, sessionId + ".jsonl")))
            .MaxBy(p => File.GetLastWriteTimeUtc(Path.Combine(p, sessionId + ".jsonl")));
        if (found == null)
        {
            _searchAgainAt[sessionId] = Moment.Now + TimeSpan.FromSeconds(3);
            return known;
        }
        if (known != null) ForgetFiles(known, sessionId);
        _projectOf[sessionId] = found;
        _searchAgainAt.Remove(sessionId);
        return found;
    }

    // Checks that the process exists and is the same one that wrote the file.
    // Windows reuses process numbers, so a leftover file could otherwise point at an unrelated program.
    private static bool IsRunning(int pid, string? expectedStart)
    {
        Process process;
        try { process = Process.GetProcessById(pid); }
        // No such process.
        catch (ArgumentException) { return false; }
        using var _ = process;
        try
        {
            // Windows writes a file time, macOS a UTC date such as "Thu Dec 31 14:23:52 2026".
            // shortcut: other forms (such as Linux's) are not checked, so a reused process number can keep a dead session listed.
            DateTime expected;
            if (OperatingSystem.IsWindows() && long.TryParse(expectedStart, out long fileTime)) expected = DateTime.FromFileTimeUtc(fileTime);
            else if (!DateTime.TryParseExact(expectedStart, "ddd MMM d HH:mm:ss yyyy", CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out expected)) return true;
            return (process.StartTime.ToUniversalTime() - expected).Duration() < TimeSpan.FromSeconds(2);
        }
        // It ended just now.
        catch (InvalidOperationException) { return false; }
        // Windows won't tell when it started, for example because it runs as administrator. Then the name decides, because
        // the number may belong to a part of Windows by now. Claude Code runs as "claude", or as "node" if installed with npm.
        catch (System.ComponentModel.Win32Exception) { return process.ProcessName.ToLowerInvariant() is "claude" or "node"; }
    }

    // Drops remembered details of sessions that have ended, so memory use stays small even after weeks.
    private void Forget(List<SessionInfo> sessions, string[] files)
    {
        var alive = sessions.Select(s => s.SessionId).ToHashSet();
        foreach (string id in _projectOf.Keys.Where(id => !alive.Contains(id)).ToList())
        {
            ForgetFiles(_projectOf[id], id);
            _projectOf.Remove(id);
        }
        foreach (string id in _searchAgainAt.Keys.Where(id => !alive.Contains(id)).ToList()) _searchAgainAt.Remove(id);
        foreach (string file in _lastGood.Keys.Except(files).ToList()) _lastGood.Remove(file);
    }

    // Forgets everything remembered about the files of one session in this project folder.
    private void ForgetFiles(string project, string sessionId)
    {
        // The log and all subagent files of a session have paths that start with this.
        string prefix = Path.Combine(project, sessionId);
        RemoveBelow(_tails, prefix);
        RemoveBelow(_metas, prefix);
        RemoveBelow(_ended, prefix);
    }

    // Forgets everything remembered about files whose path starts with this text.
    private static void RemoveBelow<T>(Dictionary<string, T> remembered, string prefix)
    {
        foreach (string path in remembered.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
            remembered.Remove(path);
    }

    // Claude Code stores times as milliseconds since 1970.
    private static DateTime FromUnix(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
}
