// Checks how the app reads and switches plugins, with made-up folders. Nothing here touches the real Claude folder.
using System.IO;
using System.Text.Json;
using VitalSignsStrip.Core;

static class PluginTests
{
    // Runs all checks of this file. "root" is a folder for made-up files, and "check" notes a result.
    public static void Run(string root, Action<bool, string> check)
    {
        string home = Path.Combine(root, "plugins-home"), project = Path.Combine(root, "plugins-project"), other = Path.Combine(root, "plugins-other");
        void Put(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
        string Make(string name, string manifest)
        {
            string folder = Path.Combine(home, "plugins", name);
            Put(Path.Combine(folder, ".claude-plugin", "plugin.json"), manifest);
            return folder;
        }
        void Enabled(string file, string entries) => Put(file, $"{{\"enabledPlugins\":{{{entries}}}}}");
        check(PluginReader.Read(home).Skills.Count == 0, "no Claude folder: no plugins, no error");

        // One plugin with everything, and others with one peculiarity each.
        string full = Make("full", """
            {"name":"typed-as","version":"1.2","description":"Does\n  much","author":{"name":"Ann"},"homepage":"https://h.example",
             "commands":["./extra/go.md"],"mcpServers":{"web":{}},"hooks":"./more.json","channels":["c"]}
            """);
        Put(Path.Combine(full, "skills", "s", "SKILL.md"), "---\nname: s-name\n---\n");
        Put(Path.Combine(full, "commands", "ignored.md"), "x");
        Put(Path.Combine(full, "extra", "go.md"), "x");
        Put(Path.Combine(full, "agents", "a.md"), "---\nname: helper\ndescription: d\n---\n");
        Put(Path.Combine(full, "hooks", "hooks.json"), "{\"hooks\":{\"SessionStart\":[],\"NewMoment\":[]}}");
        Put(Path.Combine(full, "more.json"), "{\"modules\":[\"m\"],\"Stop\":[],\"$schema\":\"x\"}");
        Put(Path.Combine(full, ".mcp.json"), "{\"mcpServers\":{\"disk\":{}}}");
        Put(Path.Combine(full, ".lsp.json"), "{\"python\":{}}");
        Directory.CreateDirectory(Path.Combine(full, "bin"));
        string asleep = Make("asleep", "{\"defaultEnabled\":false}"), bound = Make("bound", "{}"), managed = Make("managed", "{}"), local = Make("local", "{\"name\":\"local\",\"description\":\"mine\"}");
        Put(Path.Combine(home, "plugins", "known_marketplaces.json"), "{\"m\":{\"source\":{\"repo\":\"o/r\"}}}");
        Put(Path.Combine(home, "plugins", "installed_plugins.json"), JsonSerializer.Serialize(new { plugins = new Dictionary<string, object>
        {
            ["full@m"] = new[] { new { installPath = full, scope = "user", installedAt = "2026-12-01T12:00:00Z" } },
            ["asleep@m"] = new[] { new { installPath = asleep, scope = "user", version = "unknown" } },
            ["bound@m"] = new[] { new { installPath = bound, scope = "local", projectPath = project } },
            ["managed@m"] = new[] { new { installPath = managed, scope = "managed" } },
            ["gone@m"] = new[] { new { installPath = Path.Combine(root, "nowhere") } },
        } }));
        // Installed several times: listed once, with the installation a session in the folder would use.
        string twice = Path.Combine(root, "plugins-twice"), a = Make("a", "{\"version\":\"1\"}"), b = Make("b", "{\"version\":\"2\"}"), none = Path.Combine(root, "nowhere");
        Put(Path.Combine(a, "skills", "s", "SKILL.md"), "---\nname: s\n---\n"); Put(Path.Combine(b, "skills", "s", "SKILL.md"), "---\nname: s\n---\n");
        Put(Path.Combine(a, "agents", "h.md"), "---\nname: h\ndescription: d\n---\n"); Put(Path.Combine(b, "agents", "h.md"), "---\nname: h\ndescription: d\n---\n");
        Skill Twice(string? folder, params (string Path, string Scope, string? Project)[] installs)
        {
            Put(Path.Combine(twice, "plugins", "installed_plugins.json"), JsonSerializer.Serialize(new { plugins = new Dictionary<string, object> { ["p@m"] = installs.Select(i => new { installPath = i.Path, scope = i.Scope, projectPath = i.Project }) } }));
            check(SkillReader.Read(twice, folder).Skills.Count == 1 && AgentReader.Read(twice, folder).Skills.Count(s => s.Group == SkillGroup.Plugin) == 1, "a plugin installed twice: its skill and agent are listed once");
            var found = PluginReader.Read(twice, folder);
            check(found.Problems.Count == 0, "no complaint while one installation has files");
            return found.Skills.Single();
        }
        check(Twice(null, (b, "local", project), (a, "user", null)) is { Version: "1", IsOn: true }, "all projects: the installation for all");
        check(Twice(project, (b, "local", project), (a, "user", null)) is { Version: "2", IsOn: true }, "in the project: the first that counts there");
        check(Twice(project, (a, "user", null), (b, "local", project)).Version == "1", "in the project: the order of the list decides");
        check(Twice(Path.Combine(project, "sub"), (b, "local", project), (a, "user", null)).Version == "1", "without Git, a folder inside the project does not belong to it");
        string git = Path.Combine(root, "plugins-git"); Directory.CreateDirectory(Path.Combine(git, ".git"));
        foreach (var (at, start) in new[] { ("", "sub"), ("sub", ""), ("one", "two") })
            check(Twice(Path.Combine(git, start), (b, "local", Path.Combine(git, at)), (a, "user", null)).Version == "2", $"with Git, the whole repository belongs to the project: \"{at}\", \"{start}\"");
        check(Twice(project, (none, "local", project), (b, "user", null)).Version == "2", "an installation without files is skipped");
        check(Twice(null, (a, "local", project), (b, "project", other)) is { State: SkillState.ProjectOnly, Keys.Count: 0 } elsewhere && elsewhere.Details.Contains($"Installed for: you, in {project}; everyone in {other}"), "only for other projects: one line that names them");
        string general = Path.Combine(home, "settings.json"), own = SkillFolders.OwnFile(project), shared = SkillFolders.SharedFile(project);
        Enabled(general, "\"full@m\":true");
        Skill Find(SkillReport report, string id) => report.Skills.Single(p => p.Id == id);

        // What is read from the disk.
        var all = PluginReader.Read(home);
        var one = Find(all, "full@m");
        check(all.Skills.Count == 4 && all.Problems.Count == 1 && all.Problems[0].Contains("gone@m"), "a plugin without files is reported, the others are listed");
        check(one is { Group: SkillGroup.Plugin, Kind: ExtensionKind.Plugins, Name: "full", Market: "m", Version: "1.2", Description: "Does much", Source: "https://h.example", Keys: ["full@m"] }, "what the plugin says about itself");
        foreach (string line in new[] { "Author: Ann", "Installed for: all projects", "Installed: 1 December 2026", "Its parts start with: typed-as:", "Skills: s-name", "Commands: go", "Agents: helper",
                     "Runs by itself when: a session starts, NewMoment, always, it changes Claude Code itself (mod), Claude finishes", "Servers (MCP), which run by themselves: disk, web",
                     "Language servers: python", "Other: command-line programs, message channels" })
            check(one.Details.Split('\n').Contains(line), $"details have \"{line}\"");
        check(one.Remark.Contains("runs by itself") && !Find(all, "asleep@m").Remark.Contains("runs"), "only a plugin with hooks or servers runs by itself");
        check(Find(all, "asleep@m") is { State: SkillState.Off, Version: "", Source: "https://github.com/o/r" }, "a plugin can be off by itself");
        check(Find(all, "managed@m") is { Keys.Count: 0, IsOn: true, Why: "set by your organization" }, "a plugin of the organization can't be switched");
        check(Find(all, "bound@m") is { State: SkillState.ProjectOnly, Keys.Count: 0 }, "a plugin of one project is shown as such");
        check(Find(PluginReader.Read(home, project), "bound@m") is { State: SkillState.On, Keys.Count: 1 }, "in its project it can be switched");

        // The layers: own before shared before general, plugin by plugin, in both directions.
        Enabled(shared, "\"full@m\":false,\"asleep@m\":true");
        var there = PluginReader.Read(home, project);
        check(Find(there, "full@m") is { State: SkillState.Off, Inherited: SkillState.Off, IsOwn: false }, "the shared settings of a project win over the general ones");
        Enabled(own, "\"full@m\":true");
        there = PluginReader.Read(home, project);
        check(Find(there, "full@m") is { State: SkillState.On, Inherited: SkillState.Off, IsOwn: true }, "the user's own settings for a folder win over the shared ones");
        check(Find(there, "asleep@m") is { State: SkillState.On, IsOwn: false }, "a plugin that is not named there keeps the shared setting");
        Enabled(SkillFolders.OwnFile(other), "\"full@m\":false");
        all = PluginReader.Read(home, null, [project, other]);
        check(all.Own[project] == 1 && all.Own[other] == 1, "settings of its own are counted per folder");
        check(Find(all, "full@m").Elsewhere is [var (where, how)] && where == other && how == SkillState.Off, "a folder that differs is named");
        check(Find(all, "asleep@m").Elsewhere is [var (where2, how2)] && where2 == project && how2 == SkillState.On, "also if only the shared settings differ");

        // What only Claude Code knows.
        var told = ClaudePlugins.List(JsonSerializer.Serialize(new object[]
        {
            new { id = "x-verbs@builtin", displayName = "Verbs", summary = "Words", category = "interface", defaultEnabled = true },
            new { id = "x-quiet@builtin", defaultEnabled = false },
            new { id = "x-privacy@builtin", displayName = "Privacy", category = "security", defaultEnabled = true },
            new { id = "local@skills-dir", version = "unknown", scope = "user", installPath = local },
            new { id = "far@synced", summary = "From the web" },
            new { id = "full@m", errors = new[] { "It broke." } },
            new { name = "no id" },
        }))!;
        check(told.Count == 6 && ClaudePlugins.List("not a list") == null && ClaudePlugins.List("{}") == null, "Claude Code's list is read, and a wrong answer is no list");
        all = PluginReader.Read(home, null, [project], told);
        check(Find(all, "x-verbs@builtin") is { Group: SkillGroup.BuiltIn, Name: "Verbs", IsOn: true, Keys.Count: 1 } && !Find(all, "x-quiet@builtin").IsOn, "built-in plugins with their own default");
        check(Find(all, "local@skills-dir") is { Group: SkillGroup.Local, Description: "mine", Keys.Count: 1, File: not null } && Find(all, "far@synced") is { Group: SkillGroup.Synced, Keys.Count: 0 }, "plugins from a folder and from claude.ai");
        check(Find(all, "full@m") is var broken && broken.Remark.Contains("has problems") && broken.Details.Contains("Problems: It broke."), "problems are named");
        check(all.Skills.Select(p => p.Group).SequenceEqual(all.Skills.Select(p => p.Group).Order()), "the groups are in order");
        Enabled(own, "\"x-verbs@builtin\":false,\"x-privacy@builtin\":false");
        there = PluginReader.Read(home, project, null, told);
        check(Find(there, "x-verbs@builtin") is { IsOn: false, IsOwn: true }, "a folder can switch a built-in plugin");
        check(Find(there, "x-privacy@builtin") is { IsOn: true, IsOwn: false, Keys.Count: 0, Why: "on, can only be changed for all projects" }, "but not one for security");
        all = PluginReader.Read(home, null, [project], told);
        check(Find(all, "x-privacy@builtin") is { Elsewhere.Count: 0, Keys.Count: 1 } && all.Own[project] == 1, "nor is that counted for the folder");
        Put(general, "{\"enabledPlugins\":");
        check(PluginReader.Read(home) is { Problems.Count: 2, Skills.Count: 4 }, "damaged settings are reported, not fatal");

        check(ClaudePlugins.CostIn("Cost\n  Always-on:   ~1,254 tok   added") == "~1,254" && ClaudePlugins.CostIn("Always-on: 5.4k tok") == "~5.4k" && ClaudePlugins.CostIn("none") == "", "the tokens per session are found");

        // Switching: only the one entry of the text changes.
        void Same(string before, bool? on, string after, string what)
        {
            string got = SkillSwitch.ChangePlugin(before, "p@m", on);
            check(got == after, $"plugin, {what}: {got}");
        }
        const string Text = "{\n  // a remark\n  \"a\": [1,  2],\n  \"enabledPlugins\": {\n    \"p@m\": true,\n    \"q@m\": false\n  }\n}\n";
        Same(Text, false, Text.Replace("\"p@m\": true", "\"p@m\": false"), "off, the rest stays");
        Same(Text, true, Text, "on again changes nothing");
        Same(Text, null, Text.Replace("\"p@m\": true,\n    ", ""), "reset removes the entry");
        Same("{\"enabledPlugins\":{\"q@m\":true}}", null, "{\"enabledPlugins\":{\"q@m\":true}}", "reset without an entry");
        Same("{}", true, "{\n  \"enabledPlugins\": {\n    \"p@m\": true\n  }\n}", "on is written too, in a new section");
        Same("{\r\n  \"a\": 1\r\n}", false, "{\r\n  \"a\": 1,\r\n  \"enabledPlugins\": {\r\n    \"p@m\": false\r\n  }\r\n}", "line ends stay as they are");
        foreach (string damaged in new[] { "", "[]", "{\"a\":", "{\"enabledPlugins\":null}", "{\"enabledPlugins\":[]}" })
        {
            bool refused = false;
            try { SkillSwitch.ChangePlugin(damaged, "p@m", true); }
            catch (JsonException) { refused = true; }
            check(refused, $"plugin, damaged settings are left alone: {damaged}");
        }
    }
}
