// Checks the reading part of the app. It builds a made-up Claude folder in the temporary folder, reads it with the
// real code and compares the result. Run with "dotnet run --project Tests"; the exit code is the number of failures.
// "dotnet run --project Tests -- live" instead reads the real sessions on this PC and shows how long that takes.
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using VitalSignsStrip.Core;

if (args is ["live"]) { ShowLive(); return 0; }
// "-- skills" lists the real skills on this PC, to compare them with the "skill-report" skill, and "-- agents" and "-- plugins" the others.
// A name behind it is taken as the author name of the settings. It only reads.
if (args is ["skills" or "agents" or "plugins", ..])
{
    var watch = Stopwatch.StartNew();
    string home = ClaudeReader.DefaultFolder;
    var real = (args[0] switch { "agents" => AgentReader.Read(home), "plugins" => PluginReader.Read(home), _ => SkillReader.Read(home) }).ForAuthor(args.ElementAtOrDefault(1) ?? "");
    foreach (var s in real.Skills) Console.WriteLine($"{s.Group}|{s.Name}|{s.State}|{SkillReader.LastUse(s, DateTime.Now)}|{s.Source}|{s.AlsoIn}|{s.Description}");
    Console.WriteLine($"{watch.ElapsedMilliseconds} ms, built-in from {real.BuiltInFrom}. {string.Join(" ", real.Problems)}");
    return 0;
}
// "-- servers" lists the real MCP servers on this PC. It only reads.
if (args is ["servers"]) { McpTests.ShowLive(); return 0; }
// "-- tabs" shows the colours of the real terminal tabs for 20 seconds, and the time per look. It only reads.
if (args is ["tabs"]) { TabTests.ShowLive(); return 0; }
// "-- speed" shows for 20 seconds what the line about the processor's speed says on this PC, and the time per look. It only reads.
if (args is ["speed"])
{
    using var meter = new CpuSpeedMeter();
    var cpu = new CpuMeter();
    for (int i = 0; i <= 20; i++, Thread.Sleep(1000))
    {
        var watch = Stopwatch.StartNew();
        var now = meter.Read(cpu.Measure());
        Console.WriteLine($"{watch.Elapsed.TotalMilliseconds,6:0.0} ms  CPU {now.Use,3}%  {now.Spoken}");
        if (i is 1 or 20) Console.WriteLine("\n" + now.Explanation + "\n");
    }
    return 0;
}
// "-- browser" shows Claude's groups of tabs in the real Chrome; "-- chrome <number>" is for a Chrome started only for a test.
if (args is ["browser"]) { BrowserTests.ShowLive(); return 0; }
if (args is ["chrome", var chromePid]) { BrowserTests.Drive(int.Parse(chromePid)); return 0; }
// The second copy that TestHelpers starts: it starts a helper itself, says which, and then waits to be ended by force.
if (args is ["helper"])
{
    using var ping = Process.Start(new ProcessStartInfo("ping", "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
    Helpers.Add(ping);
    Console.WriteLine(ping.Id);
    Thread.Sleep(60_000);
    return 0;
}

// Stand-ins for "claude", started by TestQuestions. One never reads its question, like a program that hangs at its start. The
// other answers and ends, but leaves a program behind that keeps the line open.
if (args is ["deaf"]) { Thread.Sleep(20_000); return 0; }
if (args is ["answer"]) { Console.Write(Console.In.ReadToEnd().Length); return 3; }
if (args is ["orphan"])
{
    Console.In.ReadToEnd();
    using var left = Process.Start(new ProcessStartInfo("ping", "-n 15 127.0.0.1") { UseShellExecute = false });
    return 0;
}

int failures = 0;
string root = Path.Combine(Path.GetTempPath(), "VitalSignsStripTests-" + Guid.NewGuid());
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
    TestCpuSpeed();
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
    TestOwnFiles();
    TestErrorLog();
    TestEarlierName();
    TestHelpers();
    TestQuestions();
    TestSkills();
    TestSkillSwitch();
    AgentTests.Run(root, Check);
    PluginTests.Run(root, Check);
    McpTests.Run(root, Check);
    AuthorTests.Run(root, Check);
    BrowserTests.Run(root, Check);
    TabTests.Run(Check);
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
    WriteSession("1", self.Id, selfStarted, "s1", "waiting", "dialog open");
    Check(reader.Read() is { Totals.NeedsYou: 0 } menu && menu.Sessions[0] is { State: SessionState.Idle, StatusText: "Menu open" }, "a menu the user opened, such as /skills, does not call the user");
    WriteSession("1", self.Id, selfStarted, "s1", "waiting", "something new");
    Check(reader.Read().Sessions[0] is { State: SessionState.NeedsYou, StatusText: "Needs you" }, "an unknown reason still calls the user");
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

// What the line about the processor's speed and its note say, in every case, and when the processor counts as held back.
void TestCpuSpeed()
{
    // Numbers are written as on this PC, so the comparison must not depend on its decimal sign.
    static string Plain(string text) => text.Replace(',', '.').Replace('\u00A0', ' ');
    var full = new CpuSpeed(1.95, 2.304, 20) { Mode = PowerMode.BestPerformance, Source = new(true, 83, 42, 50, 0), Watts = 9.52, Celsius = 81.2 };
    Check(Plain(full.Line) == "4.5 GHz  ·  Best performance" && Plain(full.Spoken) == "4.5 GHz  ·  Best performance  ·  Plugged in", "speed: the normal line");
    Check(CpuSpeed.BatterySign(0) == "\uE850" && CpuSpeed.BatterySign(52) == "\uE855" && CpuSpeed.BatterySign(94) == "\uE859" && CpuSpeed.BatterySign(100) == "\uE83F" && CpuSpeed.BatterySign(null) == "\uE996", "speed: the sign of the battery shows its level");
    string note = Plain(full.Explanation);
    Check(note.StartsWith("Fast: 2.0 times its base speed of 2.3 GHz.") || note.StartsWith("Fast: 1.9 times its base speed of 2.3 GHz."), "speed: above the base speed");
    Check(note.Contains("Power mode: Best performance") && note.Contains("Plugged in. battery 83% (42 of 50 Wh). not charging") && note.Contains("uses 9.5 W") && note.Contains("about 81 °C"), "speed: the facts in the note");
    Check((full with { Speed = 1.0 }).Explanation.StartsWith("Normal speed"), "speed: at the base speed");
    Check((full with { Speed = 0.35 }).Explanation.Contains("This is normal"), "speed: slow with little to do is normal");
    Check((full with { Speed = 0.6, Use = 90 }).Explanation.Contains("at the moment"), "speed: slow and busy for a moment is no warning yet");
    Check(Plain(new CpuSpeed(null, 2.3, null).Line) == "– GHz" && new CpuSpeed(null, 2.3, null).Explanation.StartsWith("The processor's speed is being measured"), "speed: not known yet, and nothing else known");
    Check((full with { Speed = null, Measurable = false }).Explanation.StartsWith("Windows doesn't tell the processor's speed"), "speed: a PC that doesn't tell it");

    // The reasons, the surest first.
    var held = full with { Speed = 0.6, Use = 90, HeldBack = true };
    Check(Plain(held.Line) == "Held back: 1.4 GHz  ·  Best performance" && held.Explanation.Contains("Windows doesn't tell why"), "speed: held back for an unknown reason");
    Check((held with { Celsius = 95 }).Explanation.Contains("Heat is the probable"), "speed: held back while hot");
    Check((held with { Celsius = 95, Mode = PowerMode.BestEfficiency }).Explanation.Contains("\"Best power efficiency\" is the probable"), "speed: held back by the power mode");
    Check((held with { LimitedByHeat = true, Mode = PowerMode.EnergySaver }).Explanation.Contains("Windows says that this is because of heat"), "speed: held back by heat, says Windows");
    Check((held with { Source = new(false, 40, 20, 50, -12) }) is var away && Plain(away.Spoken).EndsWith("On battery") && away.Explanation.Contains("may be the reason") && away.Explanation.Contains("On battery, 40% (20 of 50 Wh), using 12 W"), "speed: held back on battery");
    Check((full with { Source = new(true, 60, null, null, 30) }).Explanation.Contains("battery 60%, charging with 30 W") && !(full with { Source = null }).Spoken.Contains("Plugged"), "speed: charging, and a PC without a battery");

    // Busy and slow has to last, without a break.
    var watch = new SlowWatch();
    var second = TimeSpan.FromSeconds(1);
    Check(!watch.Add(90, 0.6, second * 4) && !watch.Add(90, 1.2, second) && !watch.Add(90, 0.6, second * 4) && watch.Add(90, 0.6, second), "speed: held back only after five seconds on end");
    Check(!watch.Add(40, 0.6, second * 60) && !watch.Add(90, null, second * 60) && !watch.Add(null, 0.6, second * 60), "speed: never held back with little to do or without a value");
    Check(watch.Add(50, 0.94, second * 10) && !watch.Add(50, 0.95, second * 10), "speed: the limits of busy and slow");

    Check(CpuSpeedMeter.PackagePower([("RAPL_Package0_PKG", 9515), ("RAPL_Package0_PP0", 7516), ("_Total", 0)]) == 9.515 && CpuSpeedMeter.PackagePower([]) == null, "speed: the power of the whole chip only");
    Check(CpuSpeedMeter.Warmest([("a", 3542), ("b", 3010), ("c", 0)]) is > 81 and < 81.1 && CpuSpeedMeter.Warmest([("b", 3010)]) == null, "speed: sensors without a sensible value are left out");
    Check(CpuSpeedMeter.WithEnergy(new(true, 50), 50490, 41980, int.MinValue) is { Full: 50.49, Left: 41.98, Watts: null } && CpuSpeedMeter.WithEnergy(new(true, 50), 100, 50, 0).Full == null, "speed: unknown amounts of the battery are left out");

    // The real one: whatever this PC tells has to make sense.
    using var meter = new CpuSpeedMeter();
    Check(meter.Read(null).Speed == null, "speed: nothing to compare the first time");
    Thread.Sleep(1000);
    var real = meter.Read(50);
    Check(!real.Measurable || real is { Speed: > 0.05 and < 5, BaseGhz: > 0.5 and < 8 }, "speed: Windows' own value makes sense");
    meter.Reset();
    Check(meter.Read(50).Speed == null, "speed: starts afresh after a pause");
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
    Check(Placement.Widen(new(100, 50, 900, 700), 1500, all) == new Area(100, 50, 1600, 700), "a window that gets wider grows to the right");
    Check(Placement.Widen(new(2900, 50, 3700, 700), 1500, all) == new Area(2340, 50, 3840, 700), "near the right edge it moves to the left and stays on its monitor");
    Check(Placement.Widen(new(2900, 50, 3700, 700), 2500, all) == new Area(1920, 50, 3840, 700), "a window does not get wider than its monitor");
    Check(Placement.Widen(new(-200, 50, 600, 700), 1000, one) == new Area(-200, 50, 800, 700), "a window partly outside at the left stays there if it fits");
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
    Check(Starters.Of("pwsh", [Part(20), Part(20), Part(20), Part(40)], names, n => n) is ["Claude: Add search", "WindowsTerminal"], "Claude comes first, also if others started more");
    Check(Starters.IsClaude("Claude: Add search") && Starters.IsClaude("Claude Code") && Starters.IsClaude("claude") && !Starters.IsClaude("Claudette") && !Starters.IsClaude("Windows Explorer") && !Starters.IsClaude(null), "Claude is recognised as a starter");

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

    // The total: a grey line has no processes of its own, so the graphics use comes from the programs behind the lines.
    ProcessPart Draws(long id, string part, double use, long memory) => new(new(id, 0), 1, 10, false) { Gpu = new(new Dictionary<string, double> { [part] = use }, memory) };
    ProcessUse Program(string name, double? cpu, long? memory, params ProcessPart[] parts) => new(name, parts.Length, cpu, memory, 0, []) { Parts = parts };
    ProcessUse game = Program("game", 20, 300, Draws(1, "3d", 30, 5)), player = Program("player", 2.5, 100, Draws(2, "video", 10, 7)), small = Program("small", 0.5, 20, Draws(3, "3d", 4, 1));
    ProcessUse grey = new(ProcessMeter.Others, 1, 0.5, 20, 0, []), unowned = new("other", 1, 7, 80, 0, []);
    Check(ProcessTotal.Of([game, player, grey, unowned], [game, player, small]) == new ProcessTotal(30, 500, 34, 13), "the total of the whole list, with the grey lines and the busiest part of the GPU");
    Check(ProcessTotal.Of([player], [player]) == new ProcessTotal(2.5, 100, 10, 7), "the total of a filtered list");
    Check(ProcessTotal.Of([], []) == new ProcessTotal(0, 0, 0, 0), "an empty list uses nothing");
    Check(ProcessTotal.Of([Program("new", null, 10)], [Program("new", null, 10)]) == new ProcessTotal(null, 10, null, null), "a use that is not known yet is not zero");
    ProcessUse broken = Program("broken", 1, 50, new ProcessPart(new(4, 0), 1, 10, false) { Gpu = new(new Dictionary<string, double> { ["3d"] = 6 }, null) });
    Check(broken.WithGpu(broken.Parts) is { Gpu: 6, GpuMemory: null } && ProcessTotal.Of([player, broken], [player, broken]).GpuMemory == 7 && ProcessTotal.Of([broken], [broken]).GpuMemory == null,
        "an unknown amount of graphics memory is left out of the total");
    Check(new ProcessUse("mixed", 2, 1, 1, 0, []).WithGpu(player.Parts.Concat(broken.Parts)).GpuMemory == null, "a program with one unknown process has an unknown amount of graphics memory");
    Check(ProcessTotal.Share(15_000, 32_000) == $"{46.9:0.0}%" && ProcessTotal.Share(32_000, 32_000) == $"{100:0.0}%" && ProcessTotal.Share(0, 32_000) == $"{0:0.0}%", "the total as a share of all memory");
    Check(ProcessTotal.Share(100, 32_000) == $"{0.3:0.0}%" && ProcessTotal.Share(10, 32_000) == "<0.1%" && ProcessTotal.Share(null, 32_000) == "" && ProcessTotal.Share(5, 0) == "" && ProcessTotal.Share(5, null) == "", "a small share is not zero, and an unknown one is left out");

    // With an average over several looks, a program that started in between is as big as its only process.
    using (var slow = new ProcessMeter())
    {
        var every = TimeSpan.FromSeconds(1.2);
        slow.Read(every);
        slow.Read(every);
        using var late = Process.Start(new ProcessStartInfo("ping", "-n 20 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        Thread.Sleep(900);
        var average = slow.Read(every);
        late.Kill();
        Check(average?.SingleOrDefault(p => p.Name.Equals("ping", StringComparison.OrdinalIgnoreCase)) is { Memory: > 0 } added
            && added.Memory == added.Parts.Sum(part => part.Memory), "a new program uses as much memory as its processes together");
        Check(average!.All(p => p.Memory == p.Parts.Sum(part => part.Memory)), "averages of processes add up to their program");
    }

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
    Check(GpuMeter.ProcessCounter(true) == "Dedicated Usage" && GpuMeter.ProcessCounter(false) == "Local Usage", "the graphics memory of a process does not come from the counter that only grows");
    // 232 GB on a PC that can lend 16 GB: what Windows really told about OBS.
    Check(GpuMeter.Possible(244_169_756_672, 16L << 30) == null && GpuMeter.Possible(double.MaxValue, 16L << 30) == null && GpuMeter.Possible(-1, 0) == null, "an impossible amount of graphics memory is unknown");
    Check(GpuMeter.Possible(187_000_000, 16L << 30) == 187_000_000 && GpuMeter.Possible(16L << 30, 16L << 30) == 16L << 30 && GpuMeter.Possible(5, 0) == 5 && GpuMeter.Possible(0, 100) == 0, "a possible amount of graphics memory is kept");
    ProcessMeter.ReadGpu = true;
    meter.Read(TimeSpan.Zero);
    Thread.Sleep(300);
    var drawn = meter.Read(TimeSpan.Zero)!;
    Check(meter.Gpu == null ? drawn.All(p => p.Gpu == null)
        : meter.Gpu.Percent is >= 0 and <= 100 && drawn.All(p => p.Gpu <= meter.Gpu.Percent + 0.01 && p.GpuMemory is null or >= 0)
            && (meter.Gpu.MemoryTotal == 0 || drawn.SelectMany(p => p.Parts).All(part => !(part.Gpu?.Memory > meter.Gpu.MemoryTotal))), "no program uses more of the graphics processor than the whole PC");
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

// Names and versions of models, when they were used, and when a newer version took over.
void TestModelVersions()
{
    // A model with some use on these days of 30; day 29 is today.
    ModelUse Used(string model, params int[] days) =>
        new(model, new(days.Length, 0, 0, 0), Enumerable.Range(0, 30).Select(d => new Tokens(days.Contains(d) ? 1 : 0, 0, 0, 0)).ToList());
    int[] Range(int from, int to) => Enumerable.Range(from, to - from + 1).ToArray();

    Check(ModelVersion.Of("claude-opus-5-6") is { Family: "Opus", Name: "Opus 5.6" } && ModelVersion.Of("claude-haiku-4-5-20251001").Name == "Haiku 4.5"
        && ModelVersion.Of("other").Name == "other" && ModelVersion.Of("").Name == "Unknown model", "names of models");
    Check(ModelVersion.Of("claude-opus-5-10").CompareNumber(ModelVersion.Of("claude-opus-5-9")) > 0
        && ModelVersion.Of("claude-opus-5").CompareNumber(ModelVersion.Of("claude-opus-5-1")) < 0, "which version is newer");
    Check(ModelVersions.Remark(Used("m", 0, 25)) == "not used for 4 days" && ModelVersions.Remark(Used("m", 0, 26)) == "", "a model not used for more than 3 days");
    Check(ModelVersions.Remark(Used("m", 3, 29)) == "first used 26 days ago" && ModelVersions.Remark(Used("m", 2, 29)) == ""
        && ModelVersions.Remark(Used("m", 29)) == "first used today", "a model that is new");
    ModelUse old = Used("claude-opus-5-5", Range(0, 10)), fresh = Used("claude-opus-5-6", Range(13, 29)), other = Used("claude-haiku-5-5", 1);
    Check(ModelVersions.Newest([old, fresh, other]).SetEquals(["claude-opus-5-6", "claude-haiku-5-5"]), "the newest version of each family");
    Check(ModelVersions.Switches([old, fresh, other]) is [{ From: "Opus 5.5", To: "Opus 5.6", Day: 11.5 }], "a new version replaced the older one");
    Check(ModelVersions.Switches([Used("claude-opus-5-5", Range(0, 28)), fresh]).Count == 0, "both versions still in use");
    Check(ModelVersions.Switches([Used("claude-opus-5-5", Range(0, 20)), fresh]) is [{ Day: 20.5 }], "side by side for a while, then only the new one");
}

// The usage of each month is kept in the app's own files, also after the logs are gone.
void TestUsageStore()
{
    string claude = Path.Combine(root, "kept"), project = Path.Combine(claude, "projects", "P"), usage = Path.Combine(root, "kept-usage");
    Directory.CreateDirectory(project);
    var now = DateTimeOffset.Now;
    var today = DateOnly.FromDateTime(now.LocalDateTime);
    string Said(string id, int output, int daysAgo, int sent = 0, int write1h = 0) => Line(new
    {
        type = "assistant", timestamp = now.AddDays(-daysAgo), cwd = @"X:\proj", secret = "THE PROMPT",
        message = new { id, model = "claude-opus-5-6", content = new[] { new { type = "text", text = "THE ANSWER" } },
            usage = new { input_tokens = sent, output_tokens = output, cache_creation_input_tokens = 7, cache_creation = new { ephemeral_1h_input_tokens = write1h } } },
    });
    string a = Path.Combine(project, "a.jsonl"), b = Path.Combine(project, "b.jsonl");
    File.WriteAllText(a, Said("a1", 100, 60) + Said("a2", 50, 3) + Line(new { type = "ai-title", aiTitle = "First" }));
    File.WriteAllText(b, Said("b1", 10, 3, sent: 150_000, write1h: 3));
    // Each look is by a new reader, as after a restart of the app.
    (Statistics Short, Statistics Long) Look(IReadOnlyDictionary<string, ModelPrice>? prices = null, DateOnly? day = null)
    {
        var stats = new UsageStats(claude, usage);
        Check(stats.Collect(day ?? today) == null, "the usage is saved");
        return (stats.Summarize(day ?? today, 30, prices), stats.Summarize(day ?? today, 90, prices));
    }
    var (month, quarter) = Look();
    Check(month.Total.Output == 60 && quarter.Total.Output == 160 && quarter.Days.Count == 90, "30 and 90 days");
    string all = string.Concat(Directory.GetFiles(usage).Select(File.ReadAllText));
    Check(Directory.GetFiles(usage).Length >= 2 && File.Exists(Path.Combine(usage, $"{today:yyyy-MM}.json")), "one file for each month");
    Check(!all.Contains("PROMPT") && !all.Contains("ANSWER") && all.Contains("First"), "titles are kept, but not what was written");

    // Costs from the kept rows are the same as those of the single messages.
    var price = new ModelPrice(4, 20, 5, 8, 0.2, 100_000, new ModelPrice(8, 40, 10, 16, 0.4));
    var expected = price.Cost(new(0, 100, 7, 0), 0) + price.Cost(new(0, 50, 7, 0), 0) + price.Cost(new(150_000, 10, 7, 0), 3);
    Check(Look(new Dictionary<string, ModelPrice> { ["claude-opus-5-6"] = price }).Long.Cost!.Total == expected, "long messages keep their higher price");

    // The first log is deleted, and the second one, continued from it, repeats its message.
    File.Delete(a);
    File.AppendAllText(b, Said("a2", 50, 3) + Said("b2", 5, 0));
    quarter = Look().Long;
    Check(quarter.Total.Output == 165 && quarter.Sessions.Single(s => s.Id == "a") is { Title: "First", Tokens.Output: 150 }, "a deleted log still counts, and only once");
    File.Delete(b);
    Check(Look().Long.Total.Output == 165, "numbers stay after all logs are gone");
    Check(Look(day: today.AddDays(400)).Long.Total.Output == 0 && Directory.GetFiles(usage).Length >= 3, "old months are not deleted");

    // A file in an earlier form is filled again from the logs that still exist, and one that is damaged is put aside.
    string path = Path.Combine(usage, $"{today.AddDays(-60):yyyy-MM}.json");
    File.WriteAllText(path, File.ReadAllText(path).Replace("\"Version\":2", "\"Version\":0"));
    Check(new UsageStore(usage).Collected == null, "an earlier form asks for all logs");
    Check(Look().Long.Total.Output == 165 && File.ReadAllText(path).Contains("\"Version\":2"), "renewing an earlier form loses nothing");
    // A virus scanner or a backup can hold a file for a moment. That is waited for.
    using (var free = new ManualResetEventSlim())
    {
        var holder = new Thread(() => { using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None); free.Set(); Thread.Sleep(150); });
        holder.Start();
        free.Wait();
        string result = "read";
        try { _ = new UsageStore(usage); } catch (IOException e) { result = e.Message; }
        Check(result == "read", "a month in use for a moment is waited for: " + result);
        holder.Join();
    }
    File.WriteAllText(path, "{ broken");
    File.WriteAllText(a, Said("a1", 100, 60));
    Check(Look().Long.Total.Output == 165 && File.Exists(path + ".damaged"), "a damaged month is put aside and filled again");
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

    string usage = Path.Combine(root, "usage");
    var stats = new UsageStats(folder, usage);
    Statistics Look(int days = 30, Dictionary<string, ModelPrice>? prices = null)
    {
        Check(stats.Collect(today) == null, "the usage is saved");
        return stats.Summarize(today, days, prices);
    }
    var found = Look();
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
    var priced = Look(30, new() { ["claude-opus-5-6"] = new(1, 1, 1, 1, 1) });
    Check(priced.Cost!.Total.Total == priced.Models.Single(m => m.Model == "claude-opus-5-6").Tokens.Total
        && priced.Unpriced!.SequenceEqual(["claude-haiku-5-5"]), "cost leaves out models without a price and names them");
    Check(priced.Missing!.Total == priced.Models.Single(m => m.Model == "claude-haiku-5-5").Tokens, "what has no price is known in tokens");
    Check(Look().Missing!.Total == Look().Total && Look().Cost!.Total.Total == 0, "without any prices, all of it has no price");
    Check(Categorizer.Instructions("  ") == Categorizer.Instructions(null) && !Categorizer.Instructions(null).Contains("wishes"), "no wishes, only the built-in task");
    Check(Categorizer.Instructions("Cooking is Recipes").Contains("Cooking is Recipes") && Categorizer.Instructions("x").EndsWith("its category."), "the user's wishes are part of the task, the form of the answer stays last");
    TestModelVersions();
    TestCategorySpans();
    TestUsageStore();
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
    Check(Look().Sessions[0].WorkedIn.SequenceEqual(["MyApp"]), "the project of the files a session worked on");
    new CategoryStore(saved).Replace(new Dictionary<string, string> { ["z"] = "New" });
    Check(new CategoryStore(saved) is var redone && redone.Of("y") == null && redone.Of("z") == "New", "redoing replaces the categories");
    Check(found.Models[0].Days[27].Output == 20 && found.Models[0].Days[29].Total == 0, "tokens of a model by day");
    Check(found.Sessions[0].Days.SequenceEqual([27, 29]) && Look(7).Sessions[0].Days.SequenceEqual([4, 6]), "the days on which a session was used, counted from the first one shown");
    Check(found.Days.Count == 30 && found.Days[29].Tokens.Output == 10 && found.Days[27].Tokens.Output == 20, "tokens by day");

    string next = Said("m3", "claude-opus-5-6", 100);
    File.AppendAllText(main, next[..20]);
    Check(Look().Total.Output == 30, "a half-written line is left for later");
    File.AppendAllText(main, next[20..]);
    Check(Look().Total.Output == 130, "a growing log is read further");
}

// The timeline: on which days each category was worked on, and its use on such a day.
void TestCategorySpans()
{
    SessionUse Used(string id, int tokens, params int[] days) => new(id, "", "", new(0, tokens, 0, 0), [], days);
    var groups = new Dictionary<string, string> { ["a"] = "Shop", ["b"] = "Shop", ["c"] = "Guide", ["d"] = "Guide", ["f"] = "Early", ["g"] = "Free", ["h"] = "Unpriced" };
    List<CategorySpan> Of(params SessionUse[] sessions) => CategorySpans.Of(sessions, groups.GetValueOrDefault, "None", all => all.Any(s => s.Id == "h") ? new(0, 7, 0, 0) : default);

    var shop = Of(Used("a", 100, 3, 5), Used("b", 500, 5, 6, 12))[0];
    Check(shop is { Name: "Shop", Sessions: 2, From: 3, To: 12, DaysUsed: 4, Length: 10, PerDay: 150 } && shop.Runs.SequenceEqual([new(3, 3), new(5, 6), new(12, 12)]),
        "a new block begins after every day without use, and only days with use count for the average");
    Check(shop.Runs.Sum(r => r.Length) * shop.PerDay == shop.Tokens.Total, "length times height of the blocks is everything used");
    Check(Of(Used("a", 50, 29))[0] is { From: 29, To: 29, Length: 1, PerDay: 50 }, "a category used on one day only");
    Check(Of(Used("e", 900, 0), Used("a", 10, 4), Used("c", 20, 4), Used("f", 1, 2)).Select(c => c.Name).SequenceEqual(["Early", "Guide", "Shop", "None"]), "categories in the order they began, then the biggest; without a category last");
    Check(Of(Used("g", 0, 1), Used("h", 0, 1)) is [{ Name: "Unpriced", PerDay: 0, Missing.Total: 7 }], "nothing used is left out, but not what has no known price");
    Check(Of().Count == 0 && Of(Used("a", 5)).Count == 0, "no sessions, no strips");

    // The biggest that together make up 80%, but not too many. Each session is its own category here.
    string Biggest(int most, params int[] tokens) => string.Join(" ", CategorySpans.Biggest(
        CategorySpans.Of(tokens.Select((n, i) => Used($"s{i}", n, i)), id => id, "None", all => new(0, all[0].Tokens.Total == 0 ? 1 : 0, 0, 0)), 0.8, most).Select(c => c.Name));
    Check(Biggest(15, 5, 50, 10, 35) == "s1 s3", "as many of the biggest as make up 80%, in the order they began");
    Check(Biggest(15, 50, 30, 20) == "s0 s1", "exactly 80% is enough");
    Check(Biggest(3, 10, 10, 10, 10, 10) == "s0 s1 s2", "never more than the limit, also if that is less than 80%");
    Check(Biggest(15, 7) == "s0" && Biggest(2, 0, 0, 0) == "s0 s1" && Biggest(15) == "", "one alone, only unknown prices, and none at all");

    // A session that was closed and resumed eight days later goes on in the same log. A fork of it has a new number and a log that
    // repeats the messages from before.
    string claude = Path.Combine(root, "resumed"), logs = Path.Combine(claude, "projects", "P");
    Directory.CreateDirectory(logs);
    var now = DateTimeOffset.UtcNow;
    string Said(string id, int output, int daysAgo) => Line(new
    {
        type = "assistant", timestamp = now.AddDays(-daysAgo), cwd = @"X:\proj",
        message = new { id, model = "claude-opus-5-6", usage = new { input_tokens = 0, output_tokens = output } },
    });
    File.WriteAllText(Path.Combine(logs, "a.jsonl"), Said("r1", 300, 10));
    var stats = new UsageStats(claude, Path.Combine(root, "resumed-usage"));
    var today = DateOnly.FromDateTime(now.LocalDateTime);
    CategorySpan Now()
    {
        stats.Collect(today);
        return CategorySpans.Of(stats.Summarize(today, 30).Sessions, _ => "Shop", "None", _ => default).Single();
    }
    Check(Now() is { From: 19, To: 19, DaysUsed: 1, Tokens.Total: 300 }, "before it is resumed, the strip is one day long");
    File.AppendAllText(Path.Combine(logs, "a.jsonl"), Said("r2", 600, 1));
    Check(Now() is { Sessions: 1, From: 19, To: 28, Length: 10, DaysUsed: 2, Runs.Count: 2, Tokens.Total: 900, PerDay: 450 }, "a session resumed days later gives one strip with two blocks, and nothing is lost");
    File.WriteAllText(Path.Combine(logs, "b.jsonl"), Said("r1", 300, 10) + Said("r2", 600, 1) + Said("r3", 100, 0));
    Check(Now() is { From: 19, To: 29, DaysUsed: 3, Tokens.Total: 1000 }, "what a fork repeats does not count twice");
}

// The app's own files: nothing in them may get lost because a file is busy, damaged or from another version.
void TestOwnFiles()
{
    string folder = Path.Combine(root, "own"), path = Path.Combine(folder, "categories.json");
    Dictionary<string, string> One(string id, string category) => new() { [id] = category };
    new CategoryStore(path).Add(One("a", "Old"));

    // Busy when the app starts, free when it saves.
    CategoryStore store;
    using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
    {
        store = new CategoryStore(path);
        Check(store.Problem.Contains("not lost") && store.Of("a") == null, "a busy file of categories is reported");
        bool refused = false;
        try { store.MakeSure(); }
        catch (IOException) { refused = true; }
        Check(refused, "Claude is not asked while the earlier categories are not known");
        store.Add(One("b", "New"));
        Check(store.Of("b") == "New" && store.Problem != "", "an answer that comes while the file is busy is kept for later");
    }
    Check(File.ReadAllText(path).Contains("Old"), "a busy file is not replaced");
    store.TryAgain();
    Check(store.Problem == "" && new CategoryStore(path) is var after && after.Of("a") == "Old" && after.Of("b") == "New", "once the file is free, old and new categories are together");

    // Can be read, but not replaced.
    using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read)) store.Add(One("c", "Later"));
    Check(store.Problem.Contains("could not be saved") && new CategoryStore(path).Of("c") == null, "categories that can't be saved are reported");
    store.TryAgain();
    Check(store.Problem == "" && new CategoryStore(path).Of("c") == "Later", "and saved later");

    File.WriteAllText(path, "{\"a\":\"Ol");
    store = new CategoryStore(path);
    Check(store.Problem.Contains("damaged") && !File.Exists(path + ".damaged"), "a damaged file is reported and left alone at first");
    store.Add(One("d", "Fresh"));
    Check(File.ReadAllText(path + ".damaged") == "{\"a\":\"Ol" && new CategoryStore(path).Of("d") == "Fresh" && store.Problem == "", "a damaged file is copied before it is replaced");
    Check(new CategoryStore(Path.Combine(folder, "none.json")).Problem == "", "no file is no problem");

    // Settings: one unknown value must not take the others along.
    var form = new JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
    var made = new MadeUpSettings();
    OwnFile.Fill(made, "{\"Day\":\"Someday\",\"Other\":77,\"Size\":\"big\",\"old name\":\"kept\",\"Left\":null,\"Unknown\":1,\"Prices\":{\"m\":{\"Input\":2}}}", form);
    Check(made is { Day: DayOfWeek.Monday, Other: DayOfWeek.Tuesday, Size: 12, Text: "kept", Left: null } && made.Prices!["m"].Input == 2, "an unknown value only affects its own setting");
    OwnFile.Fill(made, "{\"Day\":\"Friday\",\"Size\":20}", form, skip: name => name == "Size");
    Check(made is { Day: DayOfWeek.Friday, Size: 12 }, "a setting changed meanwhile is left alone");
    foreach (string damaged in new[] { "", "{\"Day\":", "[]", "null" })
    {
        bool noticed = false;
        try { OwnFile.Fill(made, damaged, form); }
        catch (JsonException) { noticed = true; }
        Check(noticed, $"damaged settings are noticed: \"{damaged}\"");
    }
}

// Errors are noted, but one that keeps coming does not fill the file, and the file stays small.
void TestErrorLog()
{
    string path = Path.Combine(root, "log", "errors.log");
    var errors = new ErrorLog(path);
    for (int i = 0; i < 5; i++) errors.Note("Testing", new InvalidOperationException("Made up"));
    Check(File.ReadAllText(path).Split("Made up").Length == 2, "an error that repeats is noted once");
    for (int i = 0; i < 60; i++) errors.Note("Testing", new InvalidOperationException(i + new string('x', 9000)));
    Check(new FileInfo(path).Length <= ErrorLog.Largest && File.ReadAllText(path).Contains("59x"), "the error log stays small and keeps the newest");
    using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) errors.Note("Testing", new IOException("While busy"));
    Check(true, "a busy error log does no harm");
}

// What was saved under the app's earlier name is taken over once, and never replaces anything.
void TestEarlierName()
{
    string place = Path.Combine(root, "appdata"), earlier = Path.Combine(place, Product.EarlierId), present = Path.Combine(place, Product.Id);
    Check(Product.FolderIn(place) == present && !Directory.Exists(present), "without anything saved, the folder has the present name");
    Directory.CreateDirectory(Path.Combine(earlier, "usage"));
    File.WriteAllText(Path.Combine(earlier, "usage", "2026-12.json"), "numbers");
    Check(Product.FolderIn(place, mayMove: false) == earlier && Directory.Exists(earlier), "while the earlier version runs, its folder stays");
    using (File.Open(Path.Combine(earlier, "usage", "2026-12.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        Check(Product.FolderIn(place) == earlier && Directory.Exists(earlier), "a folder in use is not moved, but used as it is");
    Check(Product.FolderIn(place) == present && File.ReadAllText(Path.Combine(present, "usage", "2026-12.json")) == "numbers" && !Directory.Exists(earlier), "the folder is taken over with everything in it");
    Directory.CreateDirectory(earlier);
    File.WriteAllText(Path.Combine(earlier, "settings.json"), "old");
    Check(Product.FolderIn(place) == present && !File.Exists(Path.Combine(present, "settings.json")) && File.Exists(Path.Combine(earlier, "settings.json")), "a second folder of the earlier version is left alone");

    using (new EventWaitHandle(false, EventResetMode.AutoReset, Product.SignalOf(Product.EarlierId), out bool first))
        Check(Product.EarlierIsRunning(), "the earlier version is noticed while it runs");
}

// A helper program ends together with the app, also if the app is ended by force.
void TestHelpers()
{
    using var second = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "helper") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
    using var helper = Process.GetProcessById(int.Parse(second.StandardOutput.ReadLine()!));
    Check(!helper.HasExited, "the helper runs");
    // WARNING: ends a program by force. It is only the second copy of this test, started two lines above.
    second.Kill();
    Check(helper.WaitForExit(5000), "the helper ends when the program that started it is gone");
}

// A question to a helper always comes to an end, whatever the helper does.
void TestQuestions()
{
    // Longer than what Windows takes in before the other side has read anything.
    string question = new('q', 200_000);
    (string Result, double Seconds) Ask(string kind, int seconds)
    {
        var clock = Stopwatch.StartNew();
        var start = new ProcessStartInfo(Environment.ProcessPath!, kind) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        // Not waited for without end, so that a fault shows as a failed check and not as a test that never finishes.
        var asked = Helpers.AskAsync(start, question, TimeSpan.FromSeconds(seconds));
        try { return (asked.Wait(TimeSpan.FromSeconds(seconds + 8)) ? $"{asked.Result.Answer} {asked.Result.ExitCode}" : "still waiting", clock.Elapsed.TotalSeconds); }
        catch (AggregateException e) { return (e.InnerException!.GetType().Name, clock.Elapsed.TotalSeconds); }
    }
    Check(Ask("answer", 20).Result == "200000 3", "a long question arrives whole, and the answer and exit code come back");
    Check(Ask("deaf", 2) is { Result: "TimeoutException", Seconds: < 9 }, "a helper that never reads its question is given up");
    Check(Ask("orphan", 2) is { Result: "TimeoutException", Seconds: < 9 }, "so is one that left a program behind that keeps the line open");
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

// Skills are found in every place, with their origin and state, and only the built-in ones come from the log.
void TestSkills()
{
    string home = Path.Combine(root, "skills-home"), project = Path.Combine(root, "skills-project"), plugins = Path.Combine(home, "plugins");
    void Put(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
    string Head(string fields) => $"---\n{fields}\n---\nText";
    Check(SkillReader.Read(home).Skills.Count == 0, "no Claude folder: no skills, no error");

    Put(Path.Combine(home, "skills", "mine", "SKILL.md"), Head("name: mine\ndescription: >\n  First line\n  and second # not a remark\nmetadata:\n  author: somebody\n  source: original").Replace("\n", "\r\n"));
    Put(Path.Combine(home, "skills", "folder", "SKILL.md"), Head("name: other-name\ndescription: \"With: colon and \\\"quotes\\\"\"\nmetadata:\n  source:\n    - https://a.example\n    - https://b.example"));
    Put(Path.Combine(home, "skills", "typed", "SKILL.md"), Head("description: d\ndisable-model-invocation: true"));
    Put(Path.Combine(home, "skills", "claude", "SKILL.md"), Head("description: d\nuser-invocable: no"));
    Put(Path.Combine(home, "skills", "broken", "SKILL.md"), "no header");
    Put(Path.Combine(home, "commands", "do.md"), Head("description: a command"));
    Put(Path.Combine(home, "skills", "synced", "x", "manifest.json"), "{\"skills\":[{\"name\":\"mine\",\"source\":\"anthropic_x\",\"description\":\"s\"}]}");
    string good = Path.Combine(plugins, "good"), off = Path.Combine(plugins, "off");
    Put(Path.Combine(good, ".claude-plugin", "plugin.json"), "{\"name\":\"typed-as\",\"repository\":{\"url\":\"https://r.example\"},\"skills\":[\"./more\"]}");
    Put(Path.Combine(good, "skills", "a", "SKILL.md"), Head("name: a\ndescription: d"));
    Put(Path.Combine(good, "more", "b", "SKILL.md"), Head("description: d"));
    Put(Path.Combine(off, "SKILL.md"), Head("name: single"));
    // Commands named in the plugin's description replace those in its usual folder.
    string naming = Path.Combine(plugins, "naming");
    Put(Path.Combine(naming, ".claude-plugin", "plugin.json"), "{\"name\":\"naming\",\"commands\":[\"./other/used.md\"]}");
    Put(Path.Combine(naming, "commands", "unused.md"), Head("description: d"));
    Put(Path.Combine(naming, "other", "used.md"), Head("description: d"));
    using (var about = JsonDocument.Parse(File.ReadAllText(Path.Combine(naming, ".claude-plugin", "plugin.json"))))
        Check(SkillReader.PluginFiles(naming, about.RootElement).Select(Path.GetFileName).SequenceEqual(["used.md"]), "named commands replace the usual folder");
    Put(Path.Combine(plugins, "installed_plugins.json"), JsonSerializer.Serialize(new { plugins = new Dictionary<string, object>
    {
        ["good@m"] = new[] { new { installPath = good } }, ["off@m"] = new[] { new { installPath = off } }, ["gone@m"] = new[] { new { installPath = Path.Combine(plugins, "gone") } },
    } }));
    Put(Path.Combine(home, "settings.json"), "{ // remark\n \"skillOverrides\": {\"mine\":\"name-only\",\"other-name\":\"off\",\"loop\":\"off\",},\"enabledPlugins\":{\"off@m\":false}}");
    Put(Path.Combine(project, ".claude", "skills", "of-project", "SKILL.md"), Head("description: d"));
    string Listing(bool initial, string content, params string[] names) =>
        JsonSerializer.Serialize(new { type = "attachment", cwd = Path.Combine(project, "sub"), timestamp = "2026-12-01T10:00:00Z", attachment = new { type = "skill_listing", isInitial = initial, content, names } }) + "\n";
    Put(Path.Combine(home, "projects", "P", "s.jsonl"), "{\"type\":\"user\"}\nhalf a \"skill_listing\" li\n"
        + Listing(true, "- mine: x\n- loop: Runs\nagain - and again\n- bare\n- of-project: p\n- typed-as:a: d", "mine", "loop", "bare", "of-project", "typed-as:a")
        + Listing(false, "- later: Added", "later"));

    // Only lines with the word are taken from a log, also very long ones, but none that is cut off or only begins far behind the start.
    string big = Path.Combine(root, "big.jsonl");
    File.WriteAllText(big, "first WORD\n" + new string('x', 70_000) + " WORD é\nother\n" + new string('y', 1_000_000) + "\nlast WORD\n" + new string('z', 2_000_000) + "\ntoo late WORD\n");
    Check(SkillReader.LinesWith(big, "WORD") is ["first WORD", { Length: 70_007 } wide, "last WORD"] && wide.EndsWith("WORD é"), "lines with a word at the start of a log");
    File.WriteAllText(big, "half a line with WORD");
    Check(SkillReader.LinesWith(big, "WORD").Count == 0 && SkillReader.LinesWith(big + ".none", "WORD").Count == 0, "a half line and a missing log give none");

    var report = SkillReader.Read(home);
    var by = report.Skills.ToDictionary(s => s.Name);
    Check(by["mine"] is { Group: SkillGroup.Unknown, Author: "somebody", State: SkillState.NameOnly, Description: "First line and second" or "First line and second # not a remark" }, "own skill: " + by["mine"]);
    Check(by["mine"].AlsoIn == "claude.ai" && by["anthropic-skills:mine"] is { Group: SkillGroup.Synced, Source: "Anthropic", AlsoIn: "your own skills" }, "a skill in two places is marked");
    Check(by["folder (other-name)"] is { Group: SkillGroup.Copied, State: SkillState.Off, Description: "With: colon and \"quotes\"" } copied && copied.Source.Contains("https://a.example") && copied.Keys.Count == 2, "copied skill with another name: " + by["folder (other-name)"]);
    Check(by["mine"].Setting == SkillState.NameOnly && by["folder (other-name)"].Setting == SkillState.Off && by["typed"].Setting == SkillState.On && by["claude"].Setting == SkillState.On, "the setting is told apart from the header");
    Check(by["typed"].State == SkillState.TypedOnly && by["claude"].State == SkillState.ClaudeOnly && by["broken"] is { Group: SkillGroup.Unknown, State: SkillState.On }, "states from the header");
    Check(by["do (command)"].Keys[0] == "do", "older-style commands are listed");
    Check(by["typed-as:a"] is { Group: SkillGroup.Plugin, State: SkillState.On, Source: "https://r.example" } && by.ContainsKey("typed-as:b") && by["off:single"].State == SkillState.PluginOff, "skills of plugins");
    Check(report.Skills.Where(s => s.Group is not (SkillGroup.Mine or SkillGroup.Copied or SkillGroup.Unknown)).All(s => s.Keys.Count == 0), "only the user's skills can be switched");
    Check(string.Join(",", report.Skills.Where(s => s.Group == SkillGroup.BuiltIn).Select(s => s.Name)) == "bare,later,loop", "built-in skills come from the log, without those of the project");
    Check(by["loop"] is { State: SkillState.Off, Description: "Runs again - and again" } && by["bare"].Description == "" && report.BuiltInFrom != null, "descriptions from the log");
    Check(report.Problems is [var gone] && gone.Contains("gone@m"), "a missing plugin folder is reported");

    // The last use comes from Claude Code's own record, under the name a skill is started by.
    var noon = new DateTime(2026, 12, 29, 12, 0, 0, DateTimeKind.Local);
    long Ago(int days) => new DateTimeOffset(noon.AddDays(-days)).ToUnixTimeMilliseconds();
    Check(report.Skills.All(s => SkillReader.LastUse(s, noon) == ""), "without a record nothing is said about the last use");
    string record = JsonSerializer.Serialize(new { oauthAccount = "x", skillUsage = new Dictionary<string, object>
    {
        ["mine"] = new { usageCount = 2, lastUsedAt = Ago(0) }, ["folder"] = new { lastUsedAt = Ago(40) }, ["other-name"] = new { lastUsedAt = Ago(3) }, ["do"] = new { lastUsedAt = Ago(1) },
        ["typed-as:a"] = new { lastUsedAt = Ago(30) }, ["loop"] = new { lastUsedAt = Ago(31) }, ["bare"] = new { lastUsedAt = long.MaxValue }, ["claude"] = new { lastUsedAt = Ago(-2) }, ["later"] = "odd",
    } });
    Put(Path.Combine(home, ".claude.json"), record);
    var used = SkillReader.Read(home).Skills.ToDictionary(s => s.Name, s => SkillReader.LastUse(s, noon));
    Check(used["mine"] == "Used today" && used["do (command)"] == "Used yesterday" && used["folder (other-name)"] == "Used 3 days ago" && used["typed-as:a"] == "Used 30 days ago", "last use, the latest of both names: " + used["folder (other-name)"]);
    Check(used["loop"] == "Unused >30 days" && used["typed"] == "Unused >30 days" && used["anthropic-skills:mine"] == "Unused >30 days", "more than 30 days ago or not recorded, and a namesake is not mixed up");
    Check(used["bare"] == "Unused >30 days" && used["later"] == "Unused >30 days" && used["claude"] == "Used today", "odd values and a clock set back do no harm");
    File.Delete(Path.Combine(home, ".claude.json"));
    // With the usual folder, the record is beside it and not in it.
    string usual = Path.Combine(root, "skills-usual", ".claude");
    Put(Path.Combine(usual, "skills", "mine", "SKILL.md"), Head("name: mine"));
    Put(usual + ".json", record);
    Check(SkillReader.LastUse(SkillReader.Read(usual).Skills.Single(), noon) == "Used today", "the record beside the usual folder is found");

    // A folder's own settings win over its shared ones, and those over the general ones, skill by skill.
    string here = Path.Combine(root, "skills-here"), plain = Path.Combine(root, "skills-plain");
    Directory.CreateDirectory(plain);
    Put(SkillFolders.OwnFile(here), "{\"skillOverrides\":{\"mine\":\"on\",\"loop\":\"on\"}}");
    Put(SkillFolders.SharedFile(here), "{\"skillOverrides\":{\"mine\":\"off\",\"broken\":\"off\"},\"enabledPlugins\":{\"off@m\":true}}");
    var inHere = SkillReader.Read(home, here, [here, plain]);
    var there = inHere.Skills.ToDictionary(s => s.Name);
    Check(there["mine"] is { State: SkillState.On, IsOwn: true, Inherited: SkillState.Off } && there["broken"] is { State: SkillState.Off, IsOwn: false } && there["folder (other-name)"] is { State: SkillState.Off, IsOwn: false }, "settings of a folder: " + there["mine"]);
    Check(there["loop"].State == SkillState.On && there["off:single"].State == SkillState.On, "also for built-in skills and plugins");
    Check(inHere.Own[here] == 1 && inHere.Own[plain] == 0 && inHere.Skills.All(s => s.Elsewhere.Count == 0), "a folder's own settings are counted");
    var general = SkillReader.Read(home, null, [here, plain, Path.Combine(here, "sub")]).Skills.ToDictionary(s => s.Name);
    Check(general["mine"] is { Setting: SkillState.NameOnly, IsOwn: false, Elsewhere: [var other] } && other == (here, SkillState.On) && general["broken"].Elsewhere.Count == 1 && general["typed"].Elsewhere.Count == 0, "folders that differ are named, but not those inside them");
    Put(Path.Combine(home, "settings.json"), "{\"skillOverrides\":");
    Check(SkillReader.Read(home) is { Problems.Count: 2, Skills.Count: > 10 }, "damaged settings are reported and the skills still listed");
}

// Switching a skill changes only its entry in Claude Code's settings, and nothing at all if that is not safe.
void TestSkillSwitch()
{
    void Same(string before, SkillState state, string after, string what, params string[] keys)
    {
        string got = SkillSwitch.Change(before, keys.Length > 0 ? keys : ["s"], state);
        Check(got == after, $"{what}: {got}");
    }
    Same("{}", SkillState.Off, "{\n  \"skillOverrides\": {\n    \"s\": \"off\"\n  }\n}", "empty settings");
    Same("{\r\n  \"é\": \"ü\", // note\r\n  \"b\": [1]\r\n}\r\n", SkillState.Off, "{\r\n  \"é\": \"ü\", // note\r\n  \"b\": [1],\r\n  \"skillOverrides\": {\r\n    \"s\": \"off\"\r\n  }\r\n}\r\n", "first entry");
    string two = "{\n  \"skillOverrides\": {\n    \"ä\": \"off\",\n    \"s\": \"off\"\n  },\n  \"z\": 1.50\n}";
    Same(two, SkillState.On, "{\n  \"skillOverrides\": {\n    \"ä\": \"off\"\n  },\n  \"z\": 1.50\n}", "on removes the last entry");
    Same(two, SkillState.On, "{\n  \"skillOverrides\": {\n    \"s\": \"off\"\n  },\n  \"z\": 1.50\n}", "on removes the first entry", "ä");
    Same(two, SkillState.TypedOnly, two.Replace("\"s\": \"off\"", "\"s\": \"user-invocable-only\""), "a value is replaced");
    Same(two, SkillState.NameOnly, two.Replace("\"s\": \"off\"", "\"s\": \"off\",\n    \"n\": \"name-only\""), "an entry is added", "n");
    Same("{\"skillOverrides\":{\"s\":\"off\"}}", SkillState.On, "{\"skillOverrides\":{}}", "the only entry");
    Same("{\"skillOverrides\":{\"s\":\"off\",\"s\":\"off\"}}", SkillState.On, "{\"skillOverrides\":{}}", "a double entry");
    Same("{\"skillOverrides\":{\"name\":\"off\"}}", SkillState.Off, "{\"skillOverrides\":{\n    \"folder\": \"off\"\n  }}", "the other name is replaced", "folder", "name");
    Same("{\"a\":1,}", SkillState.On, "{\"a\":1,}", "nothing to do");
    Check(SkillSwitch.Change("{\"skillOverrides\":{\"s\":\"off\"}}", ["s"], SkillState.On, inFolder: true) == "{\"skillOverrides\":{\"s\":\"on\"}}", "in a folder, on is written");
    Check(SkillSwitch.Change("{\"skillOverrides\":{\"s\":\"on\"}}", ["s"], null, inFolder: true) == "{\"skillOverrides\":{}}", "reset removes the entry");
    Same("{\"a\":1,}", SkillState.Off, "{\"a\":1, \"skillOverrides\": {\n    \"s\": \"off\"\n  },}", "a comma at the end");
    foreach (string bad in new[] { "", "[]", "{\"a\":", "{\"skillOverrides\":null}", "{\"skillOverrides\":[]}" })
    {
        bool refused = false;
        try { SkillSwitch.Change(bad, ["s"], SkillState.Off); }
        catch (JsonException) { refused = true; }
        Check(refused, $"damaged settings are left alone: {bad}");
    }

    // Now with a real file, whose mark at the start has to stay.
    string folder = Path.Combine(root, "switch"), file = Path.Combine(folder, "settings.json"), copy = Path.Combine(folder, "app", "copy.json");
    SkillSwitch.Set(Path.Combine(Directory.CreateDirectory(folder).FullName, "none.json"), copy, text => SkillSwitch.Change(text, ["s"], SkillState.Off));
    Check(File.Exists(Path.Combine(folder, "none.json")) && !File.Exists(copy), "missing settings are created");
    SkillSwitch.Set(SkillFolders.OwnFile(Path.Combine(folder, "project")), copy, text => SkillSwitch.Change(text, ["s"], SkillState.On, inFolder: true));
    Check(File.ReadAllText(SkillFolders.OwnFile(Path.Combine(folder, "project"))).Contains("\"s\": \"on\"") && !File.Exists(copy), "a folder gets its settings file");
    byte[] original = [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(two)];
    File.WriteAllBytes(file, original);
    SkillSwitch.Set(file, copy, text => SkillSwitch.Change(text, ["s"], SkillState.On));
    Check(File.ReadAllBytes(file).AsSpan().StartsWith(original.AsSpan(0, 40)) && File.ReadAllBytes(copy).AsSpan().SequenceEqual(original), "the file is changed and the old one kept as a copy");
    SkillSwitch.Set(file, copy, text => SkillSwitch.Change(text, ["s"], SkillState.Off));
    Check(File.ReadAllBytes(file).AsSpan().SequenceEqual(original), "off again gives the same file");
    bool failed = false;
    using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
        try { SkillSwitch.Set(file, copy, text => SkillSwitch.Change(text, ["s"], SkillState.On)); }
        catch (IOException) { failed = true; }
    Check(failed && File.ReadAllBytes(file).AsSpan().SequenceEqual(original), "a busy file is left alone");
    // Readable but not replaceable, as while another program reads it.
    failed = false;
    using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        try { SkillSwitch.Set(file, copy, text => SkillSwitch.Change(text, ["s"], SkillState.On)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed = true; }
    Check(failed && File.ReadAllBytes(file).AsSpan().SequenceEqual(original) && Directory.GetFiles(folder).Length == 2, "a file that can't be replaced stays, and nothing is left behind");
}

// Settings as the app has them, for TestOwnFiles.
public sealed class MadeUpSettings
{
    public DayOfWeek Day { get; set; } = DayOfWeek.Monday;
    public DayOfWeek Other { get; set; } = DayOfWeek.Tuesday;
    public double Size { get; set; } = 12;
    [System.Text.Json.Serialization.JsonPropertyName("old name")] public string Text { get; set; } = "";
    public int? Left { get; set; } = 5;
    public Dictionary<string, ModelPrice>? Prices { get; set; }
}
