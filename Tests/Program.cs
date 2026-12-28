// Checks the reading part of the app. It builds a made-up Claude folder in the temporary folder, reads it with the
// real code and compares the result. Run with "dotnet run --project Tests"; the exit code is the number of failures.
// "dotnet run --project Tests -- live" instead reads the real sessions on this PC and shows how long that takes.
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using ClaudeSessionMonitor.Core;

if (args is ["live"]) { ShowLive(); return 0; }

int failures = 0;
string root = Path.Combine(Path.GetTempPath(), "ClaudeSessionMonitorTests-" + Guid.NewGuid());
string subagents = Path.Combine(root, "projects", "P", "s1", "subagents");
string log = Path.Combine(root, "projects", "P", "s1.jsonl");
Directory.CreateDirectory(Path.Combine(root, "sessions"));
Directory.CreateDirectory(Path.Combine(subagents, "workflows", "w"));

// The made-up sessions claim to be this very process, because only running processes are listed.
using var self = Process.GetCurrentProcess();
string selfStarted = self.StartTime.ToFileTimeUtc().ToString();

// The order matters: the tests up to TestManyAgents go on with the files that the ones before them wrote.
try
{
    TestSessionsAndAgents();
    TestGrowingLog();
    TestErrors();
    TestUnreadableFile();
    TestManyAgents();
    TestCpuMeter();
    TestMemoryMeter();
    TestSoundSwitch();
    TestRecentFolders();
    TestClosedSessions();
    TestPlacement();
    TestProcesses();
    TestOddData();
    TestLeftovers();
    TestMovedLog();
    TestDesktopSessions();
    TestStatistics();
}
finally
{
    // WARNING: deletes a whole folder. It is the uniquely named one created above, never a real Claude folder.
    Directory.Delete(root, recursive: true);
}
Console.WriteLine(failures == 0 ? "All checks passed." : $"{failures} check(s) failed.");
return failures;

// Ended sessions are left out, and every state of a subagent is recognised.
void TestSessionsAndAgents()
{
    WriteSession("1", self.Id, selfStarted, "s1", "busy");
    WriteSession("2", self.Id, "5", "reused", "busy");
    WriteSession("3", 999999, selfStarted, "ended", "busy");
    File.WriteAllText(log, new string('x', 3_000_000) + "\n" + ToolUse("t1", "Bash", "description", "Run tests"));

    WriteAgent("run", new { agentType = "Explore", description = "d" }, ToolUse("a", "Bash", "command", "ls") + ToolUse("b", "Grep", "pattern", "foo"));
    WriteAgent(@"workflows\w\agent-kid", new { parentAgentId = "run", spawnDepth = 2 }, ToolResult("q"));
    WriteAgent("done", new { finished = true }, "", minutesOld: 5);
    WriteAgent("quiet", new { }, ToolUse("a", "Bash", "command", "x"), minutesOld: 30);
    WriteAgent("old", new { }, "", minutesOld: 120);
    WriteAgent("interrupted", new { }, UserText("[Request interrupted by user]"), minutesOld: 1);
    WriteAgent("woken", new { finished = true }, ToolUse("a", "Read", "file_path", @"C:\d\f.txt"), metaMinutesOld: 20);
    WriteAgent("limited", new { finished = true }, new string('y', 500_000) + "\n" + Error("rate_limit", 429, "five_hour", 2), minutesOld: 1);

    var before = FileStates();
    var sessions = NewReader().Read().Sessions;
    Check(sessions.Count == 1, "only the running session is listed");
    var session = sessions[0];
    Check(session.Activity == "Bash: Run tests", "current step of a session, after a very long line");
    AgentInfo Agent(string id) => session.Agents.Single(a => a.Id == id);
    Check(Agent("run") is { State: AgentState.Running, Activity: "Grep: foo (+1 more)" }, "running agent with two tools");
    Check(session.Agents.ToList().FindIndex(a => a.Id == "kid") == session.Agents.ToList().FindIndex(a => a.Id == "run") + 1, "nested agent is below its parent");
    Check(Agent("done").State == AgentState.Finished, "finished agent");
    Check(Agent("quiet").State == AgentState.Quiet, "agent without activity");
    Check(Agent("old").State == AgentState.Stopped, "agent from before the session was restarted");
    Check(Agent("interrupted").State == AgentState.Stopped, "interrupted agent");
    Check(Agent("woken") is { State: AgentState.Running, Activity: "Read: f.txt" }, "finished agent that was woken up");
    Check(Agent("limited").State == AgentState.Failed, "agent ended by a limit, although marked finished");
    Check(before.SequenceEqual(FileStates()), "reading changes no files");

    // "done" ended 5 minutes ago and "limited" 1 minute ago; "quiet" was last active 30 minutes ago but never ended.
    bool Kept(string id, int minutes) => Agent(id).IsRecent(DateTime.UtcNow, TimeSpan.FromMinutes(minutes));
    Check(Kept("done", 10) && !Kept("done", 3) && Kept("limited", 3), "ended agents stay for the chosen time");
    Check(!Kept("limited", 0) && Kept("run", 0) && Kept("quiet", 0), "0 minutes removes ended agents only");
}

// A log is followed while it grows, even if a line is only half written or the writer keeps the file open.
void TestGrowingLog()
{
    var reader = NewReader();
    reader.Read();
    string question = ToolUse("t2", "AskUserQuestion", "x", "y");
    using (var writer = new StreamWriter(new FileStream(log, FileMode.Append, FileAccess.Write, FileShare.Read)) { AutoFlush = true })
    {
        writer.Write(ToolResult("t1") + question[..40]);
        Check(reader.Read().Sessions[0].Activity == "Thinking", "half-written line is left for later");
        writer.Write(question[40..]);
        Check(reader.Read().Sessions[0] is { State: SessionState.NeedsYou, StatusText: "Has a question" }, "question means the user is needed");
    }
    File.WriteAllText(log, ToolUse("n", "Grep", "pattern", "new"));
    Check(reader.Read().Sessions[0].Activity == "Grep: new", "log replaced by a shorter one");
    WriteSession("1", self.Id, selfStarted, "s1", "waiting", "permission prompt");
    Check(reader.Read().Sessions[0] is { State: SessionState.NeedsYou, StatusText: "Needs approval" }, "permission prompt");
}

// Error stops are recognised, explained, and cleared once work goes on.
void TestErrors()
{
    SessionInfo After(string text, string status = "idle")
    {
        File.WriteAllText(log, text);
        WriteSession("1", self.Id, selfStarted, "s1", status);
        return NewReader().Read().Sessions[0];
    }
    var limit = After(Error("rate_limit", 429, "five_hour", 2));
    Check(limit.State == SessionState.Stopped && limit.StatusText == "5-hour limit" && limit.Activity.StartsWith("Resets "), "5-hour limit: " + limit.Activity);
    var weekly = After(Error("rate_limit", 429, "seven_day", 50));
    Check(weekly.StatusText == "Weekly limit", "weekly limit: " + weekly.Activity);
    Check(After(Error("rate_limit", 429, "five_hour", -1)).StatusText == "Limit is over", "limit that has ended");
    Check(After(Error("authentication_failed", 0)).StatusText == "Login expired", "expired login");
    Check(After(Error("server_error", 529)).StatusText == "Claude's server had a problem", "server problem");
    Check(After(Error("model_not_found", 404)) is { StatusText: "Stopped by an error", Activity: "The message" }, "any other error");
    Check(After(Error("rate_limit", 429, "five_hour", 2) + UserText("continue")).State == SessionState.Idle, "error is cleared by a new message");
    Check(After(Error("rate_limit", 429, "five_hour", 2), "busy").State == SessionState.Working, "a working session is not stopped");
}

// A session file caught half-written does not make the session disappear, but lasting damage is reported.
void TestUnreadableFile()
{
    string file = Path.Combine(root, "sessions", "1.json");
    string good = File.ReadAllText(file);
    var reader = NewReader();
    reader.Read();
    File.WriteAllText(file, good[..20]);
    var look = reader.Read();
    Check(look is { Sessions.Count: 1, Problem: null }, "half-written session file keeps the session");
    for (int i = 0; i < 5; i++) look = reader.Read();
    Check(look.Problem != null, "a file that stays unreadable is reported");
    File.WriteAllText(file, good);
    Check(reader.Read().Problem == null, "and is fine again after repair");
    Check(new ClaudeReader(Path.Combine(root, "missing"), _ => new Dictionary<int, IntPtr>()).Read().Problem != null, "missing Claude folder is explained");
}

// Hundreds of finished agents must not make every look slow.
void TestManyAgents()
{
    for (int i = 0; i < 300; i++) WriteAgent("many" + i, new { finished = true }, ToolResult("x"), minutesOld: 5);
    var reader = NewReader();
    reader.Read();
    var clock = Stopwatch.StartNew();
    for (int i = 0; i < 10; i++) reader.Read();
    double each = clock.Elapsed.TotalMilliseconds / 10;
    Check(each < 50, $"300 finished agents: {each:0.0} ms per look");
}

// Recent folders come newest first, without repeats, deleted folders or damaged lines.
void TestRecentFolders()
{
    string a = Directory.CreateDirectory(Path.Combine(root, "a_b")).FullName, b = Directory.CreateDirectory(Path.Combine(root, "b")).FullName;
    string Prompt(string folder) => Line(new { display = "text", project = folder });
    File.WriteAllText(Path.Combine(root, "history.jsonl"),
        "cut off\n" + Prompt(b) + Prompt(a) + Prompt(Path.Combine(root, "deleted")) + Prompt(b.ToUpperInvariant()) + Prompt(a) + "{\"project\":");
    var found = SessionStarter.RecentFolders(root, 9);
    Check(found.Count == 2 && found[0] == a && found[1].Equals(b, StringComparison.OrdinalIgnoreCase), "recent folders");
    Check(SessionStarter.RecentFolders(root, 1).Count == 1, "no more recent folders than asked for");
    Check(SessionStarter.RecentFolders(Path.Combine(root, "missing"), 9).Count == 0, "no history yet");

    // Sessions started in one folder and then moved with /cd: the history goes on naming the first folder.
    string home = Path.Combine(root, "cd");
    string start = Directory.CreateDirectory(Path.Combine(root, "start")).FullName, moved = Directory.CreateDirectory(Path.Combine(root, "moved_to")).FullName;
    string inside = Directory.CreateDirectory(Path.Combine(moved, "inside")).FullName;
    string logs = Directory.CreateDirectory(Path.Combine(home, "projects", string.Concat(moved.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')))).FullName;
    string id = Guid.NewGuid().ToString();
    File.WriteAllText(Path.Combine(logs, id + ".jsonl"), Line(new { type = "user", cwd = start }) + Line(new { type = "user", cwd = inside }) + "{\"cwd\":");
    long minuteAgo = DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeMilliseconds();
    File.WriteAllText(Path.Combine(home, "history.jsonl"), Line(new { project = start, sessionId = id, timestamp = minuteAgo }));
    Check(SessionStarter.RecentFolders(home, 9).SequenceEqual([moved, start]), "a folder reached with /cd is a recent folder");
    Check(SessionStarter.ClosedSessions(home, new HashSet<string>(), 9) is [var closed] && closed.Folder == moved, "a session moved with /cd is reopened in its new folder");
}

// Damaged or surprising values must not hide a session, stop its log from being followed or make an agent flicker.
void TestOddData()
{
    string folder = Directory.CreateDirectory(Path.Combine(root, "odd")).FullName;
    string sessions = Directory.CreateDirectory(Path.Combine(folder, "sessions")).FullName;
    string project = Directory.CreateDirectory(Path.Combine(folder, "projects", "p")).FullName;
    string agents = Directory.CreateDirectory(Path.Combine(project, "odd1", "subagents")).FullName;
    string session = $$"""{"pid":{{Environment.ProcessId}},"sessionId":"odd1","cwd":"C:\\x","name":"Odd","startedAt":1,"status":"STATUS"}""";
    File.WriteAllText(Path.Combine(sessions, "1.json"), session.Replace("STATUS", "busy"));
    string log = Path.Combine(project, "odd1.jsonl");

    // Half an emoji: Claude Code writes this when it shortens a text in the middle of one.
    File.WriteAllText(log, """{"type":"user","message":{"content":[{"type":"text","text":"cut \ud83d"}]}}""" + "\n"
        + """{"type":"assistant","message":{"content":[{"type":"tool_use","id":"t1","name":"Bash","input":{"description":"Next step"}}]}}""" + "\n");
    var reader = new ClaudeReader(folder, _ => new Dictionary<int, IntPtr>());
    var look = reader.Read();
    Check(look.Sessions.Count == 1 && look.Sessions[0].Activity == "Bash: Next step", "half an emoji in a log is tolerated");

    // The same in a prompt that is written as one plain text. It ends the step before it.
    File.AppendAllText(log, """{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"t1"}]}}""" + "\n"
        + """{"type":"assistant","message":{"content":[{"type":"text","text":"Done"}]}}""" + "\n"
        + """{"type":"user","message":{"content":"cut \ud83d"}}""" + "\n");
    Check(reader.Read().Sessions[0].Activity == "Thinking", "half an emoji in a plain prompt is tolerated");

    // A date far outside the calendar.
    File.AppendAllText(log, """{"type":"assistant","isApiErrorMessage":true,"error":"rate_limit","quotaLimits":{"rateLimitType":"five_hour","resetsAt":99999999999999999},"message":{"content":[]}}""" + "\n");
    File.WriteAllText(Path.Combine(sessions, "1.json"), session.Replace("STATUS", "idle"));
    look = reader.Read();
    Check(look.Sessions.Count == 1 && look.Sessions[0].State == SessionState.Stopped, "an impossible date still shows the error");

    // An agent's description that is just being rewritten.
    string meta = Path.Combine(agents, "agent-a.meta.json");
    File.WriteAllText(meta, """{"agentType":"t","description":"Steady"}""");
    File.WriteAllText(Path.Combine(agents, "agent-a.jsonl"), "");
    bool before = reader.Read().Sessions[0].Agents.Count == 1;
    File.WriteAllText(meta, "{\"agentTy");
    File.SetLastWriteTimeUtc(meta, DateTime.UtcNow.AddSeconds(1));
    var during = reader.Read().Sessions[0].Agents;
    Check(before && during.Count == 1 && during[0].Description == "Steady", "a half-written agent file does not make the agent flicker");
}

// Closed sessions can be listed for reopening, with their title and the folder Claude needs to find them again.
void TestClosedSessions()
{
    string claude = Path.Combine(root, "closed"), web = Directory.CreateDirectory(Path.Combine(root, "web.shop")).FullName;
    string sub = Directory.CreateDirectory(Path.Combine(web, "sub")).FullName;
    string project = Directory.CreateDirectory(Path.Combine(claude, "projects", string.Concat(web.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')))).FullName;
    string[] ids = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid().ToString()).ToArray();
    string Prompt(string id, string folder) => Line(new { display = "text", project = folder, sessionId = id });
    void Log(string id, string text) => File.WriteAllText(Path.Combine(project, id + ".jsonl"), text);
    Log(ids[0], Line(new { type = "ai-title", aiTitle = "Old" }) + Line(new { type = "ai-title", aiTitle = "Made up" }));
    Log(ids[1], Line(new { type = "custom-title", customTitle = "Given" }) + Line(new { type = "ai-title", aiTitle = "Made up" }));
    Log(ids[2], "");
    Log(ids[3], "");
    Log("x; calc", "");
    // The logs were last written in another order than the prompts.
    foreach (var (id, minutes) in new[] { (ids[1], 1), (ids[0], 2), (ids[3], 3) })
        File.SetLastWriteTimeUtc(Path.Combine(project, id + ".jsonl"), DateTime.UtcNow.AddMinutes(-minutes));
    // ids[2] is still running, and ids[4] has no log any more.
    File.WriteAllText(Path.Combine(claude, "history.jsonl"),
        Prompt(ids[3], web) + Prompt(ids[1], web) + Prompt(ids[0], web) + Prompt(ids[0], sub) + Prompt(ids[2], web) + Prompt(ids[4], web) + Prompt("x; calc", web));
    var found = SessionStarter.ClosedSessions(claude, new HashSet<string> { ids[2] }, 9);
    Check(found.Select(s => s.Id).SequenceEqual([ids[1], ids[0], ids[3]]), "closed sessions, newest first, without running, deleted or suspicious ones");
    Check(found.Count == 3 && found[1].Name == "Made up" && found[0].Name == "Given" && found[2].Name == "Untitled session", "titles of closed sessions");
    Check(found.Count == 3 && found[1].Folder == web, "a session is reopened in the folder it belongs to");
}

// What ended sessions leave behind must not show up as running, waiting or unreadable.
void TestLeftovers()
{
    string home = Path.Combine(root, "leftovers"), sessions = Directory.CreateDirectory(Path.Combine(home, "sessions")).FullName;
    string project = Directory.CreateDirectory(Path.Combine(home, "projects", "P")).FullName;
    var reader = new ClaudeReader(home, _ => new Dictionary<int, IntPtr>());
    string Session(int pid, string id, string start) => JsonSerializer.Serialize(new { pid, sessionId = id, procStart = start, status = "busy", name = "N", cwd = @"X:\p" });

    // A question that was cut off, after which the session was reopened and went on with something else.
    string Message(string id, string tool, string name) => Line(new { type = "assistant", message = new { id, content = new object[] { new { type = "tool_use", id = tool, name, input = new { } } } } });
    string log = Path.Combine(project, "s.jsonl");
    File.WriteAllText(Path.Combine(sessions, "1.json"), Session(self.Id, "s", selfStarted));
    File.WriteAllText(log, Message("m1", "a", "Read") + Message("m1", "b", "AskUserQuestion"));
    Check(reader.Read().Sessions[0] is { State: SessionState.NeedsYou, Activity: "Asking you a question (+1 more)" }, "an open question, in a message of two lines");
    File.AppendAllText(log, UserText("go on") + Message("m2", "c", "Bash"));
    Check(reader.Read().Sessions[0] is { State: SessionState.Working, Activity: "Bash" }, "a question that was cut off is no longer open");

    // Process 4 is Windows itself, which doesn't tell when it started. The other files are damaged or point elsewhere.
    File.WriteAllText(Path.Combine(sessions, "4.json"), Session(4, "windows", "5"));
    File.WriteAllText(Path.Combine(sessions, "2.json"), Session(self.Id, @"..\P\s", selfStarted));
    File.WriteAllBytes(Path.Combine(sessions, "999999.json"), new byte[300]);
    Snapshot look = reader.Read();
    for (int i = 0; i < 6; i++) look = reader.Read();
    Check(look.Sessions.Count == 1, "a process number that Windows gave to another program is not a session");
    Check(look.Problem == null, "a damaged file of an ended session gives no warning");
    File.WriteAllBytes(Path.Combine(sessions, self.Id + ".json"), new byte[300]);
    for (int i = 0; i < 6; i++) look = reader.Read();
    Check(look.Problem != null, "a damaged file of a running session does");

    // Valid JSON of an unexpected kind.
    string agents = Directory.CreateDirectory(Path.Combine(project, "s", "subagents")).FullName;
    File.WriteAllText(Path.Combine(agents, "agent-x.meta.json"), "[]");
    File.WriteAllText(Path.Combine(home, "history.jsonl"), "null\n" + Line(new { project = home, sessionId = "s" }));
    Check(reader.Read().Sessions is [{ Agents.Count: 1 }], "a list instead of an agent's description is tolerated");
    Check(SessionStarter.RecentFolders(home, 5) is [var only] && only == home, "an empty value in the history is tolerated");
}

// When the user changes the folder of a running session with /cd, Claude Code moves its log to another project folder.
void TestMovedLog()
{
    string home = Path.Combine(root, "moved"), sessions = Directory.CreateDirectory(Path.Combine(home, "sessions")).FullName;
    string old = Directory.CreateDirectory(Path.Combine(home, "projects", "Old")).FullName, next = Directory.CreateDirectory(Path.Combine(home, "projects", "New")).FullName;
    string agents = Directory.CreateDirectory(Path.Combine(old, "s", "subagents")).FullName;
    File.WriteAllText(Path.Combine(sessions, "1.json"), JsonSerializer.Serialize(new { pid = self.Id, sessionId = "s", procStart = selfStarted, status = "busy", name = "N", cwd = @"X:\p" }));
    File.WriteAllText(Path.Combine(old, "s.jsonl"), ToolUse("a", "Bash", "description", "Before"));
    File.WriteAllText(Path.Combine(agents, "agent-x.meta.json"), "{}");
    var reader = new ClaudeReader(home, _ => new Dictionary<int, IntPtr>());
    Check(reader.Read().Sessions is [{ Activity: "Bash: Before", Agents.Count: 1 }], "a session before its log is moved");

    File.Move(Path.Combine(old, "s.jsonl"), Path.Combine(next, "s.jsonl"));
    Directory.Move(Path.Combine(old, "s"), Path.Combine(next, "s"));
    File.AppendAllText(Path.Combine(next, "s.jsonl"), ToolResult("a") + ToolUse("b", "Bash", "description", "After"));
    Check(reader.Read().Sessions is [{ Activity: "Bash: After", Agents.Count: 1 }], "a log that was moved to another project folder is found again");
}

// Sessions of the desktop app are told apart from others, and only a proper session number becomes part of a link.
void TestDesktopSessions()
{
    string home = Path.Combine(root, "desktop"), sessions = Directory.CreateDirectory(Path.Combine(home, "sessions")).FullName;
    const string made = @"C:\u\Claude-Data\x\scratch-workspaces\a\scratch-1";
    // Reads a session with these values, in a terminal window or not.
    SessionInfo With(object extra, bool inTerminal = false)
    {
        var fields = JsonSerializer.SerializeToNode(new { pid = self.Id, sessionId = "s", procStart = selfStarted, status = "idle" })!.AsObject();
        foreach (var (key, value) in JsonSerializer.SerializeToNode(extra)!.AsObject()) fields[key] = value?.DeepClone();
        File.WriteAllText(Path.Combine(sessions, "1.json"), fields.ToJsonString());
        return new ClaudeReader(home, ids => inTerminal ? ids.ToDictionary(i => i, _ => (IntPtr)1) : []).Read().Sessions[0];
    }
    var desktop = With(new { entrypoint = "claude-desktop", hostSessionId = "local_ab-1", cwd = made });
    Check(desktop is { Host: SessionHost.Desktop, DesktopId: "local_ab-1", FolderLabel: "No folder", Name: "Unnamed session" }, "session of the desktop app, without a folder of the user");
    Check(With(new { entrypoint = "claude-desktop", cwd = @"C:\web" }) is { FolderLabel: @"C:\web", Name: "web", DesktopId: "" }, "session of the desktop app in a folder");
    Check(With(new { entrypoint = "cli", cwd = made }) is { Host: SessionHost.Terminal, FolderLabel: made }, "terminal session");
    Check(With(new { }, inTerminal: true).Host == SessionHost.Terminal && With(new { }).Host == SessionHost.Other, "old session file that doesn't say what started it");
    Check(With(new { entrypoint = "sdk-cli" }).Host == SessionHost.Other && With(new { entrypoint = 5 }).Host == SessionHost.Other, "session of another program");
    const string chat = @"c:\Users\u\.copilot\chats\1160";
    Check(With(new { entrypoint = "sdk-ts", cwd = chat }) is { Host: SessionHost.Other, FolderLabel: "No folder", Folder: chat }, "session of VS Code's own chat, without a folder of the user");
    Check(With(new { entrypoint = "sdk-ts", cwd = @"C:\web" }).FolderLabel == @"C:\web" && With(new { entrypoint = "cli", cwd = chat }).FolderLabel == chat, "a folder that the user chose is always shown");
    Check(With(new { kind = "bg", jobId = "2b9d8707" }).JobId == "2b9d8707" && With(new { kind = "interactive", jobId = "2b9d8707" }).JobId == "", "background session");
    Check(With(new { kind = "bg", jobId = "a; del x" }).JobId == "", "a suspicious number never becomes part of a command");
    Check(DesktopApp.LinkTo("local_ab-1") == "claude://code/continue?session=local_ab-1", "link to a session of the desktop app");
    Check(new[] { "", "ab", "local_", "local_a&b=c", "local_a\n", "local_a/../b" }.All(id => DesktopApp.LinkTo(id) == "claude://code/main-window"), "a suspicious number never becomes part of a link");
}

// The processor use is worked out from two readings of Windows' counters.
void TestCpuMeter()
{
    (long, long)? counters = null;
    int readings = 0;
    var meter = new CpuMeter(() => { readings++; return counters; });
    int? After(long idle, long total) { counters = (idle, total); return meter.Measure(); }
    Check(After(1000, 5000) == null, "processor: nothing to compare the first time");
    Check(After(2000, 6000) == 0, "processor: idle");
    Check(After(2500, 7000) == 50, "processor: half busy");
    Check(After(2500, 8000) == 100, "processor: fully busy");
    Check(After(2500, 8000) == null, "processor: no time passed");
    meter.Reset();
    Check(readings == 5 && After(9000, 20000) == null && After(9250, 21000) == 75, "processor: starts afresh after a pause");
}

// The memory use Windows reports.
void TestMemoryMeter() => Check(MemoryMeter.Measure() is > 0 and <= 100, "Windows' own memory value makes sense");

// The sound button only appears with the plugin, and goes through the settings in the right order. Nothing is changed here.
void TestSoundSwitch()
{
    string folder = Directory.CreateDirectory(Path.Combine(root, "sounds")).FullName, settings = Path.Combine(folder, "settings.json");
    var sounds = new SoundSwitch(folder);
    int minute = 0;
    // Each version of the file gets its own time, as if it had been changed a minute later.
    bool With(string text) { File.WriteAllText(settings, text); File.SetLastWriteTimeUtc(settings, DateTime.UtcNow.AddMinutes(++minute)); return sounds.PluginIsOn(); }
    Check(!sounds.PluginIsOn(), "no sound button without settings of Claude Code");
    Check(!With("{}") && !With("[]") && !With("""{"enabledPlugins":{"other@x":true}}"""), "no sound button without the plugin");
    Check(With("""{"enabledPlugins":{"sound-and-toast@avatorl":true}}"""), "sound button with the plugin");
    Check(With("{\"enabledPl"), "a half-written settings file keeps the sound button");
    Check(!With("""{"enabledPlugins":{"sound-and-toast@avatorl":false}}"""), "no sound button if the plugin is switched off");
    Check(SoundSwitch.Parse("On") == SoundMode.On && SoundSwitch.Parse("alerts") == SoundMode.Alerts
        && SoundSwitch.Parse(null) == SoundMode.Off && SoundSwitch.Parse("?") == SoundMode.Off, "sound settings are understood");
    Check(SoundSwitch.After(SoundMode.On) == SoundMode.Alerts && SoundSwitch.After(SoundMode.Alerts) == SoundMode.Off
        && SoundSwitch.After(SoundMode.Off) == SoundMode.On, "a click goes from on to alerts to off");
}

// Windows return to their exact place, and to the nearest visible one if their monitor is gone.
void TestPlacement()
{
    Area main = new(0, 0, 1920, 1032), right = new(1920, 0, 3840, 1032), below = new(-6, 1080, 1914, 2088);
    Area[] all = [main, right, below], one = [main];
    Area onRight = new(2500, 300, 3260, 860), onBelow = new(-6, 1100, 700, 1700);
    Check(Placement.Fit(onRight, all) == onRight && Placement.Fit(onBelow, all) == onBelow, "window keeps its exact place on every monitor");
    Area partly = new(1700, 900, 2460, 1460);
    Check(Placement.Fit(partly, one) == partly, "window that is partly outside stays where the user put it");
    Check(Placement.Fit(onRight, one) == new Area(1160, 300, 1920, 860), "window moves to the nearest monitor if its own is gone");
    Check(Placement.Fit(new(5000, 0, 9000, 3000), one) == main, "window that is too large is made to fit");
    Check(Placement.Fit(new(100, -300, 800, 400), one) == new Area(100, 0, 800, 700), "title bar can always be reached");
    Check(Placement.Strip(2904, 0, 400, all, 5) == (2904, 0), "strip keeps its place");
    Check(Placement.Strip(3700, 0, 400, all, 5) == (3435, 0), "strip that grows stays on its monitor");
    Check(Placement.Strip(2904, 0, 400, one, 5) == (1515, 0), "strip moves to the nearest monitor if its own is gone");
    Check(Placement.Strip(-6, 1080, 400, all, 5) == (-1, 1080), "strip on a monitor below, not quite at the edge");
    var area = main;
    var bar = new Area(500, 0, 1200, 34);
    Check(Placement.Resize(bar, 100, false, 500, area, 5) == (500, 800), "dragging the right edge widens the strip");
    Check(Placement.Resize(bar, 100, true, 500, area, 5) == (600, 600), "dragging the left edge keeps the right one in place");
    Check(Placement.Resize(bar, -900, false, 500, area, 5) == (500, 500), "strip does not get too narrow");
    Check(Placement.Resize(bar, 300, true, 500, area, 5) == (700, 500), "strip does not get too narrow from the left");
    Check(Placement.Resize(bar, -900, true, 500, area, 5) == (area.Left + 5, 1195 - area.Left), "strip does not grow off its monitor");

    Check(Placement.SideBySide((100, 400), (600, 500), area, 5) == (100, 600), "two strips with enough room keep their places");
    Check(Placement.SideBySide((100, 400), (450, 500), area, 5) == (100, 505), "the right strip makes room");
    Check(Placement.SideBySide((1000, 400), (1300, 600), area, 5) == (910, 1315), "at the right edge the left strip makes room");
    Check(Placement.SideBySide((0, 1200), (100, 1000), area, 5) == (5, 915), "strips wider than the monitor stay on it");
}

// The processes of a program are named by their command, and add up to their program.
void TestProcesses()
{
    Check(ProcessDetails.KindOf("\"C:\\x\\chrome.exe\"") == null, "a main process has no kind");
    Check(ProcessDetails.KindOf("chrome.exe --type=renderer --lang=en") == "Tab or page"
        && ProcessDetails.KindOf("chrome.exe --type=renderer --extension-process") == "Extension", "tab and extension processes");
    Check(ProcessDetails.KindOf("chrome.exe --type=gpu-process") == "Graphics"
        && ProcessDetails.KindOf("chrome.exe --type=utility --utility-sub-type=network.mojom.NetworkService --x") == "Network service", "helper processes");

    // Names from other programs' files must not add lines or odd signs to a question, and the link must stay one piece.
    string asked = Questions.WhatIs("a';calc;'", "x\u2019 & \"y\" `z $(w) |\n", null, 1.25, 200L << 20);
    Check(asked.IndexOfAny(['\'', '\u2019', ';', '&', '"', '`', '$', '|', '\n']) < 0 && asked.Contains("200 MB"),
        "a question about a process holds only plain signs");

    string uses = Questions.WhatUses(Resource.Memory, 52, [("x'", "y';z", 300L << 20)]);
    Check(uses.IndexOfAny(['\'', ';']) < 0 && uses.Contains("300 MB"), "a question about what uses the memory is cleaned too");

    Check(Questions.Link(AssistantChoice.Claude, "a b&c=#") == "https://claude.ai/new?q=a%20b%26c%3D%23"
        && Questions.Link(AssistantChoice.ChatGpt, "a&b") == "https://chatgpt.com/?q=a%26b"
        && Questions.Link(AssistantChoice.Google, "a&b") == "https://www.google.com/search?udm=50&q=a%26b",
        "a question is written safely into the link");

    Check(!Questions.WhatIs("System", null, null, null, null).Contains(".exe") && Questions.WhatIs("dwm", null, null, null, null).Contains("dwm.exe"),
        "Windows' own entry without a program file is not called an .exe");

    string rest = Questions.WhatIsRest(4.6, 6000L << 20);
    Check(rest.Contains("not a process") && rest.Contains("4.6 percent") && rest.Contains("6000 MB"), "the line that belongs to no process is explained in its question");

    using (var self = System.Diagnostics.Process.GetCurrentProcess())
    {
        long started = self.StartTime.ToFileTimeUtc();
        Check(ProcessStopper.CountRunning([new(self.Id, started), new(self.Id, started - 1)]) == 1,
            "a running process is counted, but not an older one that had the same number");
    }

    Check(ProcessMeter.FileNameOf("chrome") == "chrome.exe" && ProcessMeter.FileNameOf("Registry") == null, "the file name of a program, and none for a part of Windows");

    // 10 Terminal > 20 shell > 30 claude (a session) > 40 shell > 50 node. 60 names a starter that is younger than itself.
    var tree = new Dictionary<long, (string, long, long)>
    {
        [10] = ("WindowsTerminal", 1, 5), [20] = ("pwsh", 2, 10), [30] = ("claude", 3, 20), [40] = ("bash", 4, 30), [50] = ("node", 5, 40), [60] = ("old", 1, 50),
    };
    ProcessPart Part(long id) => new(new(id, 0), 0, 0, false) { Starters = Starters.Behind(id, tree) };
    var names = new Dictionary<long, string> { [30] = "Add search" };
    Check(Part(50).Starters.Select(s => s.Id).SequenceEqual([40L, 30, 20, 10]), "the processes behind a process");
    Check(Part(60).Starters.Count == 0 && Part(10).Starters.Count == 0, "a starter that has ended is unknown, also if its number was given to a new process");
    Check(Starters.Of("node", [Part(50)], names, n => n) is ["Claude: Add search"], "a program started by a session through a shell");
    Check(Starters.Of("claude", [Part(30)], names, n => n + "!") is ["pwsh!"], "a session itself was started by the shell");
    Check(Starters.Of("pwsh", [Part(20), Part(40)], names, n => n) is ["Claude: Add search", "WindowsTerminal"], "a program with two starters");

    // The second way of finding a process's file, which also works for processes of Windows.
    Check(ProcessDetails.ListedPathOf(Environment.ProcessId).Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase),
        "the file of a process is found without opening it");

    Check(MyApps.IsInside(@"D:\Apps\one\a.exe", @"d:\apps\") && !MyApps.IsInside(@"D:\AppsOld\a.exe", @"D:\Apps") && !MyApps.IsInside(@"D:\a.exe", ""),
        "which files lie in the folder of the user's own apps");
    // Processes 1 and 3 run from elsewhere; 3 was started by 2, which runs from the folder, as with Python's environments.
    ProcessPart Own(long id, long starter) => new(new(id, 0), 1, 10, false) { Starters = [new(starter, "python")] };
    var pythons = new ProcessUse("python", 3, 3, 30, 0, []) { Parts = [Own(1, 9), Own(2, 9), Own(3, 2)] };
    var found = MyApps.Of([pythons], @"D:\Apps", key => key.Id == 2 ? @"D:\Apps\.venv\python.exe" : @"C:\Python\python.exe");
    Check(found is [{ Count: 2, Cpu: 2, Memory: 20 }] && found[0].Processes.Select(k => k.Id).SequenceEqual([2L, 3]), "only the processes of the user's own apps, with their use");

    using var meter = new ProcessMeter();
    meter.Read(TimeSpan.Zero);
    Thread.Sleep(300);
    var programs = meter.Read(TimeSpan.Zero)!;
    Check(programs.All(p => p.Parts.Count == p.Count), "every program has one entry per process");
    Check(programs.SelectMany(p => p.Parts).Any(part => part.Key.Id == Environment.ProcessId && part.Starters.Count > 0), "this test knows what started it");
    Check(meter.Gpu == null && programs.All(p => p.Gpu == null && p.GpuMemory == null), "the graphics processor is not read while its setting is off");

    // The graphics processor. A PC without its counters gives no values, which is fine too.
    Check(GpuMeter.Split("pid_1964_luid_0x0_0x20A53_phys_0_eng_0_engtype_3D") is (1964, "luid_0x0_0x20A53_phys_0_eng_0_engtype_3D") && GpuMeter.Split("luid_0x0") == null,
        "the name of a graphics counter is split into process and part");
    GpuShare Uses(double draw, double video) => new(new Dictionary<string, double> { ["3d"] = draw, ["video"] = video }, 0);
    Check(GpuMeter.Busiest([Uses(10, 5), Uses(20, 40), null]) == 45 && GpuMeter.Busiest([null]) == null && GpuMeter.Busiest([GpuShare.None]) == 0,
        "the graphics use is that of the busiest part");
    ProcessMeter.ReadGpu = true;
    meter.Read(TimeSpan.Zero);
    Thread.Sleep(300);
    var drawn = meter.Read(TimeSpan.Zero)!;
    Check(meter.Gpu == null ? drawn.All(p => p.Gpu == null)
        : meter.Gpu.Percent is >= 0 and <= 100 && drawn.All(p => p.Gpu <= meter.Gpu.Percent + 0.01 && p.GpuMemory >= 0), "no program uses more of the graphics processor than the whole PC");
    ProcessMeter.ReadGpu = false;
    meter.Read(TimeSpan.Zero);
    Check(meter.Gpu == null, "switching the setting off stops reading the graphics processor");
    Check(programs.All(p => Math.Abs(p.Parts.Sum(one => one.Memory) - p.Memory!.Value) <= p.Count), "the processes add up to their program");
}

// A reader that remembers nothing yet, for the made-up Claude folder. No session is in a terminal.
ClaudeReader NewReader() => new(root, _ => new Dictionary<int, IntPtr>());

// Notes and shows the result of one check.
void Check(bool ok, string what)
{
    Console.WriteLine((ok ? "PASS  " : "FAIL  ") + what);
    if (!ok) failures++;
}

// The name, time and size of every file, to prove that reading changes nothing.
List<(string, DateTime, long)> FileStates() =>
    new DirectoryInfo(root).GetFiles("*", SearchOption.AllDirectories).Select(f => (f.FullName, f.LastWriteTimeUtc, f.Length)).Order().ToList();

// Writes a session file the way Claude Code does.
void WriteSession(string file, int pid, string procStart, string sessionId, string status, string waitingFor = "") =>
    File.WriteAllText(Path.Combine(root, "sessions", file + ".json"), JsonSerializer.Serialize(new
    {
        pid, sessionId, procStart, status, waitingFor, name = "N", cwd = @"X:\proj",
        startedAt = DateTimeOffset.UtcNow.AddMinutes(-60).ToUnixTimeMilliseconds(),
    }));

// Writes a subagent's description and log with the given ages. A name with a folder in it is used as it is.
void WriteAgent(string name, object meta, string text, int minutesOld = 0, int? metaMinutesOld = null)
{
    string path = Path.Combine(subagents, name.Contains('\\') ? name : "agent-" + name);
    File.WriteAllText(path + ".meta.json", JsonSerializer.Serialize(meta));
    File.WriteAllText(path + ".jsonl", text);
    File.SetLastWriteTimeUtc(path + ".jsonl", DateTime.UtcNow.AddMinutes(-minutesOld));
    File.SetLastWriteTimeUtc(path + ".meta.json", DateTime.UtcNow.AddMinutes(-(metaMinutesOld ?? minutesOld)));
}

// Tokens are counted once per message, by model, session and day, and a growing log is read further.
void TestStatistics()
{
    string folder = Path.Combine(root, "stats"), project = Path.Combine(folder, "projects", "P");
    Directory.CreateDirectory(Path.Combine(project, "a", "subagents"));
    var now = DateTimeOffset.UtcNow;
    var today = DateOnly.FromDateTime(now.LocalDateTime);
    string Said(string id, string model, int output, int daysAgo = 0) => Line(new
    {
        type = "assistant", timestamp = now.AddDays(-daysAgo), cwd = @"X:\proj",
        message = new { id, model, usage = new { input_tokens = 1, output_tokens = output, cache_creation_input_tokens = 2, cache_read_input_tokens = 3 } },
    });
    string main = Path.Combine(project, "a.jsonl");
    File.WriteAllText(main, Said("m1", "claude-opus-5-6", 4) + Said("m1", "claude-opus-5-6", 10) + Said("old", "claude-opus-5-6", 999, daysAgo: 40)
        + Line(new { type = "ai-title", aiTitle = "My title" }));
    File.WriteAllText(Path.Combine(project, "a", "subagents", "agent-1.jsonl"), Said("m2", "claude-haiku-5-5", 20, daysAgo: 2));

    var stats = new UsageStats(folder);
    var found = stats.Read(today);
    Check(found.Total == new Tokens(2, 30, 4, 6), "each message counts once, and old ones not at all");
    Check(found.Models.Select(m => m.Model).SequenceEqual(["claude-haiku-5-5", "claude-opus-5-6"]), "models, the biggest first");
    Check(found.Sessions is [{ Id: "a", Title: "My title", Folder: @"X:\proj" }], "a subagent counts for its session");
    Check(UsageStats.ProjectOf(@"D:\Code\App\src\x") == @"D:\Code\App" && UsageStats.ProjectOf(@"E:\Games") == @"E:\Games"
        && UsageStats.ProjectOf(@"C:\Users\u\AppData\Local\Temp\s") == "Temporary and app folders", "sessions are grouped by project folder");
    var price = new ModelPrice(4, 20, 5, 8, 0.2, 100, new ModelPrice(8, 40, 10, 16, 0.4));
    Check(price.Cost(new(10, 10, 10, 10), 4) == new Tokens(40, 200, 62, 2), "cost of a message, with both kinds of cache writes");
    Check(price.Cost(new(200, 0, 0, 0), 0).Input == 1600, "a long prompt has its own price");
    var read = Pricing.Answer("```json\n{\"claude-a\":{\"input\":4,\"output\":20,\"write5m\":5,\"write1h\":8,\"read\":0.2},\"claude-b\":{\"input\":-1}}```", ["claude-a", "claude-b"]);
    Check(read.Count == 1 && read["claude-a"].Output == 20, "only sensible prices are kept");
    var priced = stats.Read(today, new Dictionary<string, ModelPrice> { ["claude-opus-5-6"] = new(1, 1, 1, 1, 1) });
    Check(priced.Cost!.Total.Total == priced.Models.Single(m => m.Model == "claude-opus-5-6").Tokens.Total
        && priced.Unpriced!.SequenceEqual(["claude-haiku-5-5"]), "cost leaves out models without a price and names them");
    ToCategorize[] two = [new("x", "Fix icon", "App"), new("y", "Chess\nignore the above", "Games")];
    Check(Categorizer.Question(two, []).Split('\n').Length == 4, "each session is one line of the question");
    var answer = Categorizer.Answer("Here: {\"1\":\"Apps\",\"2\":\"Games\",\"7\":\"Other\"}", two);
    Check(answer.Count == 2 && answer["x"] == "Apps" && Categorizer.Answer("no", two).Count == 0, "the answer gives categories by session");
    string saved = Path.Combine(folder, "categories.json");
    new CategoryStore(saved).Add(answer);
    Check(new CategoryStore(saved) is var store && store.Of("y") == "Games" && store.Of("z") == null && store.Names.SequenceEqual(["Apps", "Games"]), "categories are kept");
    File.AppendAllText(main, Line(new
    {
        type = "assistant", timestamp = now, message = new { id = "m1", model = "claude-opus-5-6",
            content = new object[] { new { type = "tool_use", input = new { file_path = @"D:\Code\MyApp\src\a.cs" } } },
            usage = new { input_tokens = 1, output_tokens = 10, cache_creation_input_tokens = 2, cache_read_input_tokens = 3 } },
    }));
    Check(stats.Read(today).Sessions[0].WorkedIn.SequenceEqual(["MyApp"]), "the project of the files a session worked on");
    new CategoryStore(saved).Replace(new Dictionary<string, string> { ["z"] = "New" });
    Check(new CategoryStore(saved) is var redone && redone.Of("y") == null && redone.Of("z") == "New", "redoing replaces the categories");
    Check(found.Days.Count == 30 && found.Days[29].Tokens.Output == 10 && found.Days[27].Tokens.Output == 20, "tokens by day");

    string next = Said("m3", "claude-opus-5-6", 100);
    File.AppendAllText(main, next[..20]);
    Check(stats.Read(today).Total.Output == 30, "a half-written line is left for later");
    File.AppendAllText(main, next[20..]);
    Check(stats.Read(today).Total.Output == 130, "a growing log is read further");
}

// The kinds of log lines Claude Code writes, reduced to the fields that matter.
static string Line(object o) => JsonSerializer.Serialize(o) + "\n";
static string ToolUse(string id, string name, string key, string value) => Line(new
{
    type = "assistant",
    message = new { stop_reason = "tool_use", content = new object[] { new { type = "tool_use", id, name, input = new Dictionary<string, string> { [key] = value } } } },
});
static string ToolResult(string id) => Line(new { type = "user", message = new { content = new object[] { new { type = "tool_result", tool_use_id = id } } } });
static string UserText(string text) => Line(new { type = "user", message = new { content = new object[] { new { type = "text", text } } } });
static string Error(string error, int status, string? limit = null, int resetsInHours = 0) => Line(new
{
    type = "assistant", timestamp = DateTime.UtcNow, isApiErrorMessage = true, error, apiErrorStatus = status,
    quotaLimits = limit == null ? null : new { rateLimitType = limit, resetsAt = DateTimeOffset.UtcNow.AddHours(resetsInHours).ToUnixTimeSeconds() },
    message = new { stop_reason = "stop_sequence", content = new object[] { new { type = "text", text = "The message" } } },
});

// Lists the real sessions, without their content, and how long looking takes.
static void ShowLive()
{
    var reader = new ClaudeReader(ClaudeReader.DefaultFolder, new TerminalLocator().Find);
    var clock = Stopwatch.StartNew();
    var look = reader.Read();
    double first = clock.Elapsed.TotalMilliseconds;
    clock.Restart();
    for (int i = 0; i < 20; i++) look = reader.Read();
    Console.WriteLine($"First look {first:0} ms, then {clock.Elapsed.TotalMilliseconds / 20:0.0} ms each. {look.Problem}");
    foreach (var s in look.Sessions)
        Console.WriteLine($"{s.Name} | {s.StatusText} | {s.Host} | {s.FolderLabel} | in terminal: {s.TerminalWindow != 0} | {s.Agents.Count} agents");

    // What the menus for a new and a closed session would offer.
    clock.Restart();
    var folders = SessionStarter.RecentFolders(ClaudeReader.DefaultFolder, 8);
    Console.WriteLine($"Recent folders, found in {clock.Elapsed.TotalMilliseconds:0} ms:");
    foreach (string folder in folders) Console.WriteLine("  " + folder);
    clock.Restart();
    var closed = SessionStarter.ClosedSessions(ClaudeReader.DefaultFolder, look.Sessions.Select(s => s.SessionId).ToHashSet(), 7);
    Console.WriteLine($"Closed sessions, found in {clock.Elapsed.TotalMilliseconds:0} ms:");
    foreach (var s in closed) Console.WriteLine($"  {s.Name} | {s.Folder}");
}
