// Checks how the app finds agents and blocks them, with made-up folders. The real Claude folder is not used.
using System.IO;
using System.Text.Json;
using VitalSignsStrip.Core;

static class AgentTests
{
    // Runs all checks of this file. "root" is a folder for made-up files, and "check" notes a result.
    public static void Run(string root, Action<bool, string> check)
    {
        Reading(Path.Combine(root, "agents"), check);
        Blocking(check);
    }

    // Writes a made-up file, and the header of an agent.
    private static void Put(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
    private static string Head(string fields) => $"---\n{fields}\n---\nText";

    // The groups, names, details and states.
    private static void Reading(string root, Action<bool, string> check)
    {
        string home = Path.Combine(root, "home"), agents = Path.Combine(home, "agents"), repo = Path.Combine(root, "repo"), sub = Path.Combine(repo, "sub"), other = Path.Combine(root, "other");
        check(AgentReader.Read(home).Skills.Count == 0, "agents: no Claude folder, no agents, no error");

        Put(Path.Combine(agents, "mine.md"), Head("name: mine\ndescription: Does things\nmodel: haiku\ntools:\n  - Read\n  - Bash\nmetadata:\n  author: somebody\n  source: original"));
        Put(Path.Combine(agents, "deep", "copied.md"), Head("name: copied\ndescription: d\nmodel: inherit\ndisallowedTools: [\"Write\", \"Edit\"]\nmetadata:\n  source: https://a.example"));
        Put(Path.Combine(agents, "unknown.md"), Head("name: unknown\ndescription: d\ntools: Read, Grep"));
        Put(Path.Combine(agents, "twin1.md"), Head("name: twin\ndescription: d"));
        Put(Path.Combine(agents, "twin2.md"), Head("name: twin\ndescription: d"));
        Put(Path.Combine(agents, "bracket.md"), Head("name: a(b)\ndescription: d"));
        Put(Path.Combine(agents, "note.md"), "Only a note");
        Put(Path.Combine(agents, "colon.md"), Head("name: a:b\ndescription: d"));
        Put(Path.Combine(agents, "empty.md"), Head("name: no-description"));

        string good = Path.Combine(home, "plugins", "good"), listed = Path.Combine(home, "plugins", "listed"), off = Path.Combine(home, "plugins", "off");
        Put(Path.Combine(good, ".claude-plugin", "plugin.json"), "{\"name\":\"typed-as\",\"repository\":\"https://r.example\"}");
        Put(Path.Combine(good, "agents", "a.md"), Head("name: worker\ndescription: d"));
        Put(Path.Combine(good, "agents", "review", "nameless.md"), Head("description: d"));
        Put(Path.Combine(listed, ".claude-plugin", "plugin.json"), "{\"agents\":[\"./other/x.md\",\"./gone.md\"]}");
        Put(Path.Combine(listed, "other", "x.md"), Head("name: x\ndescription: d"));
        Put(Path.Combine(listed, "agents", "unused.md"), Head("name: unused\ndescription: d"));
        Put(Path.Combine(off, "agents", "o.md"), Head("name: o\ndescription: d"));
        Put(Path.Combine(home, "plugins", "installed_plugins.json"), JsonSerializer.Serialize(new { plugins = new Dictionary<string, object>
        {
            ["good@m"] = new[] { new { installPath = good } }, ["listed@m"] = new[] { new { installPath = listed } }, ["off@m"] = new[] { new { installPath = off } },
        } }));

        // Two sessions: Explore is missing in the newer one, because it was already blocked then.
        string Listing(params string[] names) => JsonSerializer.Serialize(new { type = "attachment", timestamp = "2026-12-01T10:00:00Z", attachment = new
        {
            type = "agent_listing_delta", isInitial = true, builtInTypes = names, addedTypes = names.Append("typed-as:worker"),
            addedLines = names.Select(n => $"- {n}: About {n} (see docs) (Tools: {(n == "Plan" ? "*" : "Read, Bash")})"),
        } }) + "\n";
        string older = Path.Combine(home, "projects", "P", "1.jsonl"), newer = Path.Combine(home, "projects", "P", "2.jsonl");
        Put(older, "{\"half \"agent_listing_delta\"\n" + Listing("Explore", "Plan", "deleted-builtin"));
        for (int i = 0; i < 5; i++) Put(newer.Replace("2.", $"2{i}."), Listing("Plan"));
        File.SetCreationTimeUtc(older, DateTime.UtcNow.AddDays(-3));

        string deny(params string[] rules) => JsonSerializer.Serialize(new { permissions = new { deny = rules }, enabledPlugins = new Dictionary<string, bool> { ["off@m"] = false } });
        Put(Path.Combine(home, "settings.json"), deny("Agent(Explore)", "Task(copied)", "Read(./x)", "Agent(worker)", "Agent(nowhere)", "Agent(web-fetch)"));

        var all = AgentReader.Read(home, others: [repo, other]);
        Skill Get(SkillReport from, string name) => from.Skills.FirstOrDefault(s => s.Name == name) ?? new(SkillGroup.Mine, "missing: " + name, "", "", SkillState.PluginOff, null);
        var mine = Get(all, "mine");
        check(mine is { Group: SkillGroup.Unknown, Author: "somebody", Description: "Does things", Remark: "haiku", Details: "Model: haiku\nTools: Read, Bash", State: SkillState.On, Kind: ExtensionKind.Agents }, $"agents: own one with tools below each other: {mine}");
        check(Get(all, "copied") is { Group: SkillGroup.Copied, Source: "https://a.example", State: SkillState.Off, Remark: "", Details: "Model: the same as the session\nTools: all except Write, Edit" }, "agents: copied one, blocked with the older word Task");
        check(Get(all, "unknown") is { Group: SkillGroup.Unknown, Details: "Model: the same as the session\nTools: Read, Grep" }, "agents: origin not recorded");
        check(all.Skills.Where(s => s.Name == "twin").Select(s => s.AlsoIn).Order().SequenceEqual(["twin1.md (Claude Code uses only one of them)", "twin2.md (Claude Code uses only one of them)"]), "agents: two of the same name point at each other");
        check(Get(all, "a(b)").Keys.Count == 0, "agents: a name with brackets can't be switched");
        check(all.Problems.Count == 2 && all.Problems.Any(p => p.Contains("colon.md")) && all.Problems.Any(p => p.Contains("empty.md")), "agents: ignored files are reported, a note is not");
        check(Get(all, "typed-as:worker") is { Group: SkillGroup.Plugin, IsOn: true, Source: "https://r.example" }, "agents: the short name of a plugin's agent does not block it");
        check(Get(all, "typed-as:review:nameless").IsOn, "agents: folder and file name in a plugin");
        check(Get(all, "listed:x").IsOn && Get(all, "listed:unused").State == SkillState.PluginOff && !all.Skills.Any(s => s.Name.EndsWith("unused")), "agents: the plugin's own list replaces its folder");
        check(Get(all, "off:o") is { State: SkillState.PluginOff, Keys.Count: 0 }, "agents: plugin switched off");
        check(Get(all, "Plan") is { Group: SkillGroup.BuiltIn, IsOn: true, Description: "About Plan (see docs)", Details: "Tools: all" }, "agents: built-in one from a log");
        check(Get(all, "Explore") is { Group: SkillGroup.BuiltIn, State: SkillState.Off, Details: "Tools: Read, Bash" }, "agents: a blocked built-in one is found in an older log");
        check(!all.Skills.Any(s => s.Name == "deleted-builtin"), "agents: an older log adds nothing else");
        check(Get(all, "web-fetch") is { Group: SkillGroup.BuiltIn, State: SkillState.Off, Keys.Count: 1 } && Get(all, "nowhere") is { Group: SkillGroup.Unknown, State: SkillState.Off }, "agents: a blocked one that no log names stays in the list");
        check(all.BuiltInFrom != null, "agents: the time of the log");

        // A folder in a repository, with settings of its own, shared ones and agents of the project.
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        Put(Path.Combine(repo, ".claude", "agents", "m.md"), Head("name: mine\ndescription: of the project"));
        Put(SkillFolders.OwnFile(sub), deny("Agent(unknown)", "Agent(Explore)"));
        Put(SkillFolders.SharedFile(sub), deny("Agent(typed-as:worker)"));
        var there = AgentReader.Read(home, sub, [sub, other]);
        check(Get(there, "unknown") is { State: SkillState.Off, IsOwn: true, Inherited: SkillState.On, Keys.Count: 1 }, "agents: blocked by the folder's own setting");
        check(Get(there, "Explore") is { State: SkillState.Off, Keys.Count: 0, Why: "off in all projects" }, "agents: a folder can't allow what is blocked everywhere");
        check(Get(there, "typed-as:worker") is { State: SkillState.Off, Keys.Count: 0, Why: "off for everyone in this project" }, "agents: blocked by the shared setting");
        check(Get(there, "mine") is { IsOn: true, Why: "replaced by the project's own agent" }, "agents: replaced by one of the project, found above the folder");
        check(Get(there, "Plan") is { IsOn: true, IsOwn: false, Why: "" }, "agents: the rest stays on in the folder");
        check(there.Own[sub] == 2 && there.Own[other] == 0, "agents: settings of a folder are counted");
        check(Get(AgentReader.Read(home, others: [sub]), "unknown").Elsewhere is [(var where, SkillState.Off)] && where == sub, "agents: all projects tell which folder blocks one");
        check(Get(AgentReader.Read(home, others: [sub]), "Explore").Elsewhere.Count == 0, "agents: no remark if it is blocked everywhere anyway");
        check(AgentReader.Read(home, others: [sub]).Own[sub] == 2, "agents: the count is the same while all projects are shown");
        Put(SkillFolders.OwnFile(other), deny("Agent"));
        check(AgentReader.Read(home, other).Skills.Where(s => s.State != SkillState.PluginOff).All(s => s is { State: SkillState.Off, Keys.Count: 0 } || s.Name == "a(b)"), "agents: a rule for all blocks every one");
        check(Get(AgentReader.Read(home, others: [other]), "Plan").Elsewhere.Count == 1, "agents: a folder that blocks all is named");
        Put(Path.Combine(home, "settings.json"), "{\"permissions\":{\"deny\":\"Agent(mine)\"}}");
        check(Get(AgentReader.Read(home), "mine").IsOn, "agents: rules in an unexpected form are passed over");
    }

    // The text of the settings after a click.
    private static void Blocking(Action<bool, string> check)
    {
        void Same(string before, bool blocked, string after, string what, string name = "Explore")
        {
            string got = SkillSwitch.ChangeAgent(before, name, blocked);
            check(got == after, $"agent switch, {what}: {got}");
        }
        void Refused(string before, string what, string name = "Explore")
        {
            string? got = null;
            try { got = SkillSwitch.ChangeAgent(before, name, true); }
            catch (JsonException) { }
            check(got == null, $"agent switch, refused: {what}");
        }
        const string new1 = "{\n  \"permissions\": {\n    \"deny\": [\n      \"Agent(Explore)\"\n    ]\n  }\n}";
        Same("{}", true, new1, "no settings yet");
        Same("{\n  \"model\": \"opus\"\n}", true, "{\n  \"model\": \"opus\",\n  \"permissions\": {\n    \"deny\": [\n      \"Agent(Explore)\"\n    ]\n  }\n}", "no permissions yet");
        Same("{\r\n  \"permissions\": {\r\n    \"allow\": [\"Read\"]\r\n  }\r\n}", true, "{\r\n  \"permissions\": {\r\n    \"allow\": [\"Read\"],\r\n    \"deny\": [\r\n      \"Agent(Explore)\"\r\n    ]\r\n  }\r\n}", "no list yet, Windows line ends");
        Same("{\n  \"permissions\": {\n    \"deny\": []\n  }\n}", true, "{\n  \"permissions\": {\n    \"deny\": [\n      \"Agent(Explore)\"\n    ]\n  }\n}", "empty list");
        Same("{\"permissions\":{\"deny\":[\"Read(./é)\"]}}", true, "{\"permissions\":{\"deny\":[\"Read(./é)\", \"Agent(Explore)\"]}}", "list in one line");
        const string lines = "{\n  // a remark\n  \"permissions\": {\n    \"deny\": [\n      \"Edit(~/x)\", // why\n      \"Read(//e/!!! A/**)\"\n    ],\n    \"defaultMode\": \"plan\"\n  }\n}";
        string added = lines.Replace("A/**)\"", "A/**)\",\n      \"Agent(Explore)\"");
        Same(lines, true, added, "list in several lines, with remarks");
        Same(added, false, lines, "allowed again: the same text as before");
        Same(added, true, added, "already blocked");
        Same(lines, false, lines, "already allowed");
        Same(new1, false, "{\n  \"permissions\": {\n    \"deny\": []\n  }\n}", "the only rule");
        Same("{\"permissions\":{\"deny\":[\"Task(Explore)\",\"Agent(Explorer)\",\"Agent( Explore )\",\"Agent\",{\"a\":[1]},\"Read(Explore)\"]}}", false,
            "{\"permissions\":{\"deny\":[\"Agent(Explorer)\",\"Agent\",{\"a\":[1]},\"Read(Explore)\"]}}", "every form of the rule goes, the others stay");
        Same("{\"permissions\":{\"deny\":[\"Agent(b)\",]}}", true, "{\"permissions\":{\"deny\":[\"Agent(b)\", \"Agent(p:a)\",]}}", "a comma at the end, agent of a plugin", "p:a");
        Refused("", "empty file");
        Refused("{\"permissions\":", "half a file");
        Refused("{\"permissions\":null}", "permissions without content");
        Refused("{\"permissions\":[]}", "permissions as a list");
        Refused("{\"permissions\":{\"deny\":\"x\"}}", "deny as a text");
        Refused("{\"permissions\":{\"deny\":null}}", "deny without content");
        foreach (string name in new[] { "", "*", "a(b)", "a)", "a\nb", " a" }) Refused("{}", $"the name \"{name}\"", name);
    }
}
