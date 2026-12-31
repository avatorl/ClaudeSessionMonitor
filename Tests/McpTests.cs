// Checks how the app finds MCP servers, says what is known about them and blocks them, with made-up folders. The real Claude
// folder is only read by ShowLive.
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using VitalSignsStrip.Core;

static class McpTests
{
    // Runs all checks of this file. "root" is a folder for made-up files, and "check" notes a result.
    public static void Run(string root, Action<bool, string> check)
    {
        Reading(Path.Combine(root, "mcp"), check);
        Calls(Path.Combine(root, "mcp-calls"), check);
        Running(check);
        Answers(check);
        Blocking(check);
    }

    // Lists the real servers on this PC. It only reads; the counted calls are kept in a temporary folder, which is deleted again.
    public static void ShowLive()
    {
        string usage = Path.Combine(Path.GetTempPath(), "VitalSignsStripTests-" + Guid.NewGuid());
        var stats = new UsageStats(ClaudeReader.DefaultFolder, usage);
        var today = DateOnly.FromDateTime(DateTime.Now);
        var watch = Stopwatch.StartNew();
        stats.Collect(today);
        var calls = stats.CallsOf(today, 30);
        Console.WriteLine($"Calls since {calls.Since}, read in {watch.ElapsedMilliseconds} ms");
        for (int i = 0; i < 2; i++)
        {
            watch.Restart();
            var all = McpReader.Read(ClaudeReader.DefaultFolder, null, [], calls, null, RunningServers.Now(ClaudeReader.DefaultFolder));
            Console.WriteLine($"Look {i + 1}: {watch.ElapsedMilliseconds} ms. {string.Join(" ", all.Problems)}");
            if (i == 1) foreach (var s in all.Skills) Console.WriteLine($"\n{s.Group} | {s.Name} | {s.State} | {s.Remark} | {s.Source} | {SkillReader.LastUse(s, DateTime.Now)} | {s.Problem} | {string.Join(", ", s.Elsewhere)}\n  {s.Description}\n  {s.Details.Replace("\n", "\n  ")}");
        }
        Directory.Delete(usage, recursive: true);
    }

    // Writes a made-up file.
    private static void Put(string path, object content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content as string ?? JsonSerializer.Serialize(content));
    }

    private static Skill Get(SkillReport from, string name) => from.Skills.FirstOrDefault(s => s.Name == name) ?? new(SkillGroup.Mine, "missing: " + name, "", "", SkillState.PluginOff, null);
    private static object Deny(params string[] names) => new { deniedMcpServers = names.Select(n => new { serverName = n }) };

    // The groups, what is said about each server, and the states, also in folders.
    private static void Reading(string root, Action<bool, string> check)
    {
        string home = Path.Combine(root, "home"), repo = Path.Combine(root, "repo"), sub = Path.Combine(repo, "sub"), other = Path.Combine(root, "other"), logs = Path.Combine(home, "projects", "P");
        check(McpReader.Read(home).Skills.Count == 0, "servers: no Claude folder, no servers, no error");
        Directory.CreateDirectory(Path.Combine(repo, ".git")); Directory.CreateDirectory(sub); Directory.CreateDirectory(other);

        var program = new { type = "stdio", command = @"C:\tools\my-server.exe", args = new[] { "--key", "SECRET-1" }, env = new { TOKEN = "SECRET-2" } };
        object Web(string host) => new { type = "http", url = $"https://{host}/SECRET-3?key=SECRET-4", headers = new { Authorization = "SECRET-5" } };
        Put(Path.Combine(home, ".claude.json"), new
        {
            mcpServers = new Dictionary<string, object> { ["files"] = program, ["web.docs"] = Web("docs.example"), ["dead"] = program, ["by-url"] = Web("bad.example") },
            claudeAiMcpEverConnected = new[] { "claude.ai Team Chat", "claude.ai Mail" },
            projects = new Dictionary<string, object>
            {
                [repo.Replace('\\', '/')] = new { mcpServers = new Dictionary<string, object> { ["only-here"] = program }, disabledMcpServers = new[] { "web.docs" }, enabledMcpjsonServers = new[] { "agreed" }, disabledMcpjsonServers = new[] { "refused" } },
            },
        });
        Put(Path.Combine(repo, ".mcp.json"), new { mcpServers = new Dictionary<string, object> { ["agreed"] = program, ["refused"] = program, ["asks"] = program, ["files"] = Web("project.example") } });
        Put(Path.Combine(home, "mcp-needs-auth-cache.json"), new Dictionary<string, object> { ["claude.ai Mail"] = new { timestamp = 1 } });
        string on = Path.Combine(home, "plugins", "on"), offPlugin = Path.Combine(home, "plugins", "off");
        Put(Path.Combine(on, ".claude-plugin", "plugin.json"), new { name = "typed-as", mcpServers = new { inner = program } });
        Put(Path.Combine(offPlugin, ".mcp.json"), new { quiet = program });
        Put(Path.Combine(home, "plugins", "installed_plugins.json"), new { plugins = new Dictionary<string, object> { ["on@m"] = new[] { new { installPath = on } }, ["off@m"] = new[] { new { installPath = offPlugin } } } });

        string Said(object attachment, string folder = @"X:\none", string by = "cli") => JsonSerializer.Serialize(new { type = "attachment", timestamp = "2026-12-01T10:00:00Z", cwd = folder, entrypoint = by, attachment }) + "\n";
        object Tools(string[] names, string[]? full = null, string[]? removed = null, object[]? failed = null) => new { type = "deferred_tools_delta", addedNames = names, addedLines = names, removedNames = removed ?? [], surfacedNames = full ?? [], failedMcpServers = failed ?? [] };
        // The oldest session still knew the tools of the server that is dead now, and names one that was deleted since.
        Put(Path.Combine(logs, "1.jsonl"), Said(Tools(["mcp__dead__old_tool", "mcp__deleted__x"])));
        Put(Path.Combine(logs, "2.jsonl"), "{\"half \"deferred_tools_delta\"\n"
            + Said(Tools(["Read", "mcp__files__read", "mcp__files__write__all", "mcp__gone__x", "mcp__claude-in-chrome__click", "mcp__claude_ai_Team_Chat__send", "mcp__plugin_built-in_docs__search", "mcp__of-project__x", "mcp__late__y"], full: ["mcp__claude_ai_Team_Chat__send"],
                failed: [new { name = "dead", errorCode = "CONNECT_TIMEOUT", error = "no answer from https://a.example/SECRET-6" }, new { name = "web.docs", errorCode = "CONNECTION_CLOSED" }]), repo)
            + Said(new { type = "mcp_instructions_delta", addedNames = new[] { "files", "plugin:built-in:docs" }, addedBlocks = new[] { "## files\n# Heading\n\n**Reads** and `writes`\nfiles.", "## plugin:built-in:docs\n" + new string('w', 200) + " " + new string('v', 200) } })
            + Said(Tools(["mcp__web_docs__find"], removed: ["mcp__gone__x"])) + Said(new { type = "prompt_snapshot", leadingTools = new[] { "Read", "mcp__claude-in-chrome__click", "mcp__claude-in-chrome__only_in_full" } }));
        Put(Path.Combine(logs, "3.jsonl"), Said(Tools(["mcp__of-desktop-app__z"]), by: "claude-desktop"));
        File.SetCreationTimeUtc(Path.Combine(logs, "1.jsonl"), DateTime.UtcNow.AddDays(-3));
        Put(Path.Combine(repo, ".mcp.json"), new { mcpServers = new Dictionary<string, object> { ["agreed"] = program, ["refused"] = program, ["asks"] = program, ["files"] = Web("project.example"), ["of-project"] = program } });

        string settings = Path.Combine(home, "settings.json");
        var disabled = new Dictionary<string, bool> { ["off@m"] = false };
        Put(settings, new { enabledPlugins = disabled, deniedMcpServers = new object[] { new { serverName = "claude.ai Team Chat" }, new { serverUrl = "https://*.example/SECRET-3*" }, new { serverName = "nowhere" }, new { serverName = "ide" }, "odd", new { serverName = "" } } });
        Put(settings, File.ReadAllText(settings).Replace("https://*.example", "https://bad.example"));

        var all = McpReader.Read(home, others: [sub, other]);
        check(Get(all, "files") is { Group: SkillGroup.Added, IsOn: true, Description: "Reads and writes files.", Remark: "2 tools   ~20 tokens", Source: "", Kind: ExtensionKind.Servers, Keys: ["files"] }, $"servers: one on this PC: {Get(all, "files")}");
        check(Get(all, "files").Details.Contains("Tools (2): read, write__all"), "servers: its tools, also one with __ in its name");
        check(Get(all, "web.docs") is { Source: "docs.example", IsOn: true, Problem: "" }, "servers: one online, which connected after a first failure");
        check(Get(all, "web.docs").Elsewhere is [(var where, SkillState.Off)] && where == repo, "servers: switched off in one folder with /mcp");
        check(Get(all, "dead") is { Problem: "did not connect in the last session: no answer", Remark: "1 tool" } dead && dead.Details.Contains("(address)"), $"servers: one that does not answer, with the tools from an older session: {Get(all, "dead")}");
        check(Get(all, "by-url") is { State: SkillState.Off, Keys.Count: 0, Why: "off, a rule blocks its address or command" }, "servers: blocked by its address");
        check(Get(all, "Team Chat") is { Group: SkillGroup.Synced, State: SkillState.Off, Keys: ["claude.ai Team Chat"] } chat && chat.Remark == "1 tool   ~10+ tokens", $"servers: a connector, blocked, with a tool loaded from the start: {Get(all, "Team Chat").Remark}");
        check(Get(all, "Mail") is { IsOn: true, Problem: McpCheck.SignIn }, "servers: one that needs a sign-in");
        check(Get(all, "typed-as:inner") is { Group: SkillGroup.Plugin, IsOn: true, Keys: ["plugin:typed-as:inner"] } && Get(all, "off:quiet") is { State: SkillState.PluginOff, Keys.Count: 0 }, "servers: those of plugins");
        check(Get(all, "built-in:docs") is { Group: SkillGroup.Plugin, Keys: ["plugin:built-in:docs"] } docs && docs.Description == new string('w', 200) + " …", "servers: one of a plugin without files, from a log, and a long text is cut between words");
        check(Get(all, "claude-in-chrome") is { Group: SkillGroup.BuiltIn, IsOn: true, Description: "Lets Claude work in your Chrome browser" } chrome && chrome.Remark == "2 tools   ~10+ tokens", $"servers: a built-in one, from a log, with a tool that is only named as loaded: {Get(all, "claude-in-chrome").Remark}");
        check(Get(all, "ide") is { Group: SkillGroup.BuiltIn, State: SkillState.Off } && Get(all, "nowhere") is { Group: SkillGroup.Unknown, State: SkillState.Off, Keys.Count: 1 }, "servers: a blocked one that no log names stays in the list");
        check(Get(all, "late").Group == SkillGroup.Unknown && Get(all, "deleted").Group == SkillGroup.Unknown, "servers: named only by a recent session");
        check(new[] { "gone", "of-project", "of-desktop-app", "only-here", "asks", "" }.All(n => !all.Skills.Any(s => s.Name == n)), "servers: not those of a project, of another program or ones that went away");
        check(!string.Join("\n", all.Skills.Select(s => s.ToString() + string.Join(",", s.Keys))).Contains("SECRET"), "servers: nothing private from their settings or messages is passed on");
        check(all.BuiltInFrom != null && all.Problems.Count == 0, "servers: the time of the log, and no problems");

        // In a folder with servers and settings of its own.
        Put(SkillFolders.OwnFile(sub), Deny("dead", "claude-in-chrome")); Put(SkillFolders.SharedFile(sub), Deny("typed-as", "plugin:typed-as:inner"));
        var there = McpReader.Read(home, sub, [sub, other]);
        check(Get(there, "only-here") is { Group: SkillGroup.Local, IsOn: true, Keys.Count: 1 } && Get(there, "agreed") is { Group: SkillGroup.Local, IsOn: true, Why: "" }, "servers: those of the folder's project");
        check(Get(there, "refused") is { State: SkillState.Off, Keys.Count: 0, Why: "you rejected it for this project" } && Get(there, "asks") is { State: SkillState.Off, Setting: SkillState.On, Why: "waits for your approval", Keys.Count: 1 }, "servers: rejected and not approved yet");
        check(Get(there, "files") is { Group: SkillGroup.Local, Source: "project.example" }, "servers: the project's own one replaces the general one");
        check(Get(there, "web.docs") is { State: SkillState.Off, Keys.Count: 0, Why: "off in this folder, /mcp in a session changes that" }, "servers: switched off with /mcp");
        check(Get(there, "dead") is { State: SkillState.Off, IsOwn: true, Inherited: SkillState.On, Keys.Count: 1, Problem: "" }, "servers: blocked by the folder's own setting");
        check(Get(there, "Team Chat") is { Keys.Count: 0, Why: "off in all projects" } && Get(there, "typed-as:inner") is { State: SkillState.Off, Keys.Count: 0, Why: "off for everyone in this project" }, "servers: a folder can't allow what is blocked elsewhere");
        check(there.Own[sub] == 2 && there.Own[other] == 0 && McpReader.Read(home, others: [sub]).Own[sub] == 2, "servers: settings of a folder are counted");
        check(Get(McpReader.Read(home, others: [sub]), "claude-in-chrome").Elsewhere is [(var place, SkillState.Off)] && place == sub, "servers: all projects tell which folder blocks one");

        // The answer of a check counts more than an old failure, and running copies are shown.
        var now = McpReader.Read(home, null, null, null, new Dictionary<string, string> { ["dead"] = "", ["files"] = "does not connect" },
            new RunningServers([new(1, 0, 0, 1), new(2, 5, 1, 300L << 20)], new HashSet<long> { 1 }, _ => "\"C:\\tools\\my-server.exe\" --key SECRET-1"));
        check(Get(now, "dead") is { Problem: "" } well && well.Remark.EndsWith("1 running, 300 MB   connected") && Get(now, "files").Problem == "does not connect", $"servers: after a check: {Get(now, "dead").Remark}");
        Put(settings, "{\"deniedMcpServers\":\"files\",\"disableClaudeAiConnectors\":true}");
        check(Get(McpReader.Read(home), "files").IsOn && Get(McpReader.Read(home), "Mail") is { State: SkillState.Off, Keys.Count: 0 }, "servers: rules in an unexpected form are passed over, and all connectors can be off");
    }

    // Counting the calls in the logs, keeping them, and what the view says about them.
    private static void Calls(string root, Action<bool, string> check)
    {
        string claude = Path.Combine(root, "claude"), usage = Path.Combine(root, "usage"), a = Path.Combine(claude, "projects", "P", "a.jsonl"), b = Path.Combine(claude, "projects", "P", "s", "subagents", "agent-b.jsonl");
        var now = DateTimeOffset.Now;
        var today = DateOnly.FromDateTime(now.LocalDateTime);
        string Used(string id, string tool, int daysAgo) => JsonSerializer.Serialize(new
        {
            type = "assistant", timestamp = now.AddDays(-daysAgo), message = new { id = "m" + id, model = "claude-opus-5-6", content = new object[] { new { type = "tool_use", id, name = tool, input = new { text = "PRIVATE" } } }, usage = new { output_tokens = 1 } },
        }) + "\n";
        Put(a, Used("1", "mcp__files__read", 5) + Used("1", "mcp__files__read", 5) + Used("2", "mcp__files__read", 5) + Used("3", "Read", 0) + Used("4", "mcp__files__write", 2) + Used("5", "mcp__old__x", 40));
        Put(b, Used("2", "mcp__files__read", 5) + Used("6", "mcp__files__read", 0));
        ServerCalls Look() { var stats = new UsageStats(claude, usage); check(stats.Collect(today) == null, "the calls are saved"); return stats.CallsOf(today, 30); }
        var calls = Look();
        check(calls.Since == today.AddDays(-40) && calls.Rows.Sum(r => r.Calls) == 4 && calls.Rows.Single(r => r.Day == today.AddDays(-5)).Calls == 2, "calls: each counts once, also if two logs repeat it");
        File.Delete(a);
        check(Look().Rows.Sum(r => r.Calls) == 4, "calls: they stay after the log is gone");
        check(!string.Concat(Directory.GetFiles(usage).Select(File.ReadAllText)).Contains("PRIVATE"), "calls: only the names of tools are kept");

        Put(Path.Combine(claude, ".claude.json"), new { mcpServers = new { files = new { command = "x" }, unused = new { command = "y" } } });
        var all = McpReader.Read(claude, calls: calls);
        check(SkillReader.LastUse(Get(all, "files"), DateTime.Now) == "Used today" && Get(all, "files").Details.Contains("Calls in the last 30 days: 4\nMost used: read 3, write 1"), $"calls: shown with the server: {Get(all, "files").Details}");
        check(SkillReader.LastUse(Get(all, "unused"), DateTime.Now) == "Unused >30 days", "calls: a server without any in 40 days");
        var young = calls with { Since = today.AddDays(-15) };
        check(SkillReader.LastUse(Get(McpReader.Read(claude, calls: young), "unused"), DateTime.Now).StartsWith("No use recorded since ") && SkillReader.DaysUnused(Get(McpReader.Read(claude, calls: young), "unused"), DateTime.Now) == 15, "calls: nothing is claimed about the time before the record");
        check(SkillReader.LastUse(Get(McpReader.Read(claude), "files"), DateTime.Now) == "", "calls: no dot while they are not counted yet");
    }

    // Finding the copies of a server among the processes.
    private static void Running(Action<bool, string> check)
    {
        const long mb = 1 << 20;
        var commands = new Dictionary<long, string>
        {
            [10] = "C:\\WINDOWS\\system32\\cmd.exe /d /e:on /v:off /s /c \"my-server ^\"--start^\"\"", [20] = "\"C:\\Program Files\\nodejs\\node.exe\" C:\\s\\index.js --key abc", [30] = "\"C:\\Git\\bash.exe\" -c \"node C:\\s\\index.js --key abc\"",
            [40] = "node other.js", [50] = "my-server --start", [60] = "my-server-2 --start",
        };
        RunningProcess[] all =
        [
            new(1, 100, 0, mb), new(2, 100, 0, mb), new(3, 100, 0, mb), new(10, 110, 1, 5 * mb), new(11, 120, 10, 20 * mb), new(12, 130, 11, 75 * mb), new(20, 110, 1, 40 * mb), new(30, 110, 1, mb), new(40, 110, 2, mb),
            // One in no session, one with another name, and one whose number of a starter belongs to a younger process.
            new(50, 110, 3, mb), new(60, 110, 2, mb), new(13, 105, 12, 900 * mb), new(0, 0, 0, mb),
        ];
        var running = new RunningServers(all, new HashSet<long> { 1, 2 }, id => commands.GetValueOrDefault(id, ""));
        check(running.Of("my-server", ["--start"]) == (1, 100 * mb), $"running: through the command prompt, with all it started: {running.Of("my-server", ["--start"])}");
        check(running.Of("node", ["C:\\s\\index.js", "--key", "${KEY}"]) == (1, 40 * mb), "running: a program with a space in its path, not a command that only mentions it");
        check(running.Of("my-server", ["--stop"]).Count == 0 && running.Of("", []).Count == 0 && running.Of("cmd", ["/c", "my-server"]).Count == 1, "running: other arguments, no command, and the command prompt itself");
        check(running.Of("cmd", ["/c", "${ROOT}/serve.cmd"]).Count == 0 && running.Of("cmd", ["/c", "${ROOT}"]).Count == 0, "running: a placeholder in the command of a server does not match everything");
        check(ProcessMeter.Now().Any(p => p.Id == Environment.ProcessId && p.Memory > mb), "running: this very process is among those of Windows");
    }

    // Reading what "claude mcp list" says.
    private static void Answers(Action<bool, string> check)
    {
        var said = McpCheck.Read("Checking MCP server health…\r\n\r\nclaude.ai Team Chat: https://x.example/a - ✔ Connected\r\nfiles: files --start - - Not checked (folder not trusted; run `claude` here)\nplugin:a:b: cmd /c - x - ✘ Failed to connect — CONNECTION_CLOSED: Connection closed\n"
            + "slow: node a.js - ✘ Failed to connect — CONNECT_TIMEOUT: timed out\nodd: x - ✘ Failed to connect\nsign: https://y.example (HTTP) - ! Needs authentication\noff: x - ⊘ Disabled for this project (re-enable via /mcp)\nnew: x - ⏸ Pending approval (run `claude` here)\n");
        check(said.Count == 6 && said["claude.ai Team Chat"] == "" && said["files"].StartsWith("was not checked") && said["plugin:a:b"] == "does not connect: it ended right after its start"
            && said["slow"] == "does not connect: no answer" && said["odd"] == "does not connect" && said["sign"] == McpCheck.SignIn, "check: every kind of answer: " + string.Join("; ", said));
        check(McpCheck.Read("No MCP servers configured.").Count == 0, "check: no servers");
    }

    // The text of the settings after a click.
    private static void Blocking(Action<bool, string> check)
    {
        void Same(string before, bool blocked, string after, string what, string name = "files")
        {
            string got = SkillSwitch.ChangeServer(before, name, blocked);
            check(got == after, $"server switch, {what}: {got}");
        }
        void Refused(string before, string what, string name = "files")
        {
            string? got = null;
            try { got = SkillSwitch.ChangeServer(before, name, true); }
            catch (JsonException) { }
            check(got == null, $"server switch, refused: {what}");
        }
        const string one = "{\n  \"deniedMcpServers\": [\n    { \"serverName\": \"files\" }\n  ]\n}";
        Same("{}", true, one, "no settings yet");
        Same("{\r\n  \"model\": \"opus\" // why\r\n}", true, "{\r\n  \"model\": \"opus\",\r\n  \"deniedMcpServers\": [\r\n    { \"serverName\": \"files\" }\r\n  ] // why\r\n}", "no list yet, Windows line ends and a remark");
        Same("{\n  \"deniedMcpServers\": []\n}", true, one, "empty list");
        string two = one.Replace("\"files\" }", "\"files\" },\n    { \"serverName\": \"claude.ai Käse \\\"x\\\"\" }");
        Same(one, true, two, "a second one, with special letters", "claude.ai Käse \"x\"");
        Same(two, false, one, "allowed again: the same text as before", "claude.ai Käse \"x\"");
        Same(one, false, "{\n  \"deniedMcpServers\": []\n}", "the only one");
        Same(one, true, one, "already blocked");
        Same("{\"a\":1}", false, "{\"a\":1}", "already allowed");
        Same("{\"deniedMcpServers\":[{\"serverUrl\":\"files\"},{\"serverName\":\"files\"},\"files\",{\"serverName\":\"files2\"},{ \"serverName\" : \"files\" },{\"serverCommand\":[\"files\"]}]}", false,
            "{\"deniedMcpServers\":[{\"serverUrl\":\"files\"},\"files\",{\"serverName\":\"files2\"},{\"serverCommand\":[\"files\"]}]}", "every entry with its name goes, all others stay");
        Refused("", "empty file"); Refused("{\"deniedMcpServers\":", "half a file"); Refused("{\"deniedMcpServers\":null}", "no list"); Refused("{\"deniedMcpServers\":{}}", "another form");
        foreach (string name in new[] { "", " a", "a ", "a\nb" }) Refused("{}", $"the name \"{name}\"", name);
    }
}
