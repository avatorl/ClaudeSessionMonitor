// Finds the agents (subagents) Claude Code can start on this PC, where each came from and whether it is blocked. It only reads:
// the agent files, Claude Code's settings and lists of plugins, and the beginning of session logs. The rules are those of the
// "agent-report" skill; no script and no question to Claude is needed.
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VitalSignsStrip.Core;

public static class AgentReader
{
    // How many of the newest lists of built-in agents are put together. One alone can miss an agent that was blocked in the
    // folder of that session.
    private const int ListsToJoin = 5;

    // The agents known to be built in. Only needed for one that was blocked so long ago that no recent log names it.
    private static readonly string[] KnownBuiltIn = ["claude", "claude-code-guide", "Explore", "general-purpose", "Plan", "statusline-setup", "web-fetch"];

    // Looks at everything once; call it in the background. With a folder, the states are those of a session started there.
    // An agent is switched off by a "deny" rule, and such a rule in any of the settings counts. So a folder can block an agent
    // for itself, but it can't allow one that is blocked for all projects.
    public static SkillReport Read(string claudeFolder, string? folder = null, IReadOnlyList<string>? others = null)
    {
        var problems = new List<string>();
        var agents = new List<Skill>();
        using var settings = SkillReader.Json(Path.Combine(claudeFolder, "settings.json"), problems);
        using var own = folder == null ? null : SkillReader.Json(SkillFolders.OwnFile(folder), problems);
        using var shared = folder == null ? null : SkillReader.Json(SkillFolders.SharedFile(folder), problems);
        HashSet<string> mine = Blocked(own?.RootElement), ours = Blocked(shared?.RootElement), general = Blocked(settings?.RootElement);

        ReadPersonal(claudeFolder, agents, problems);
        ReadPlugins(claudeFolder, folder, SkillReader.Layers("enabledPlugins", own, shared, settings), agents, problems);
        var from = ReadBuiltIn(claudeFolder, agents, [.. mine, .. ours, .. general]);

        var names = agents.Where(a => a.Keys.Count > 0).Select(a => a.Keys[0]).ToHashSet(StringComparer.Ordinal);
        var replaced = folder == null ? [] : ProjectAgents(claudeFolder, folder);
        for (int i = 0; i < agents.Count; i++)
        {
            if (agents[i].Keys.Count > 0) agents[i] = WithState(agents[i], folder != null, mine, ours, general);
            // An agent of the project with the same name is used instead of a personal one.
            if (agents[i] is { IsOn: true, Why: "", Group: < SkillGroup.Plugin } && replaced.Contains(agents[i].Name)) agents[i] = agents[i] with { Why = "replaced by the project's own agent" };
        }
        var counts = Compare(others ?? [], folder == null, names, agents, problems);
        return new(agents.OrderBy(a => a.Group).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList(), problems, from, counts);
    }

    // ---------- Whether an agent is blocked ----------

    // The agents that a settings file blocks, or "*" if it blocks all. "Task" is the older word for "Agent".
    private static HashSet<string> Blocked(JsonElement? settings)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var rules = SkillReader.Field(SkillReader.Field(settings, "permissions"), "deny");
        if (rules.ValueKind != JsonValueKind.Array) return names;
        foreach (var rule in rules.EnumerateArray())
            if (RuleName(rule.TextValue()) is { } name) names.Add(name);
        return names;
    }

    // The agent a rule is about, "*" for all agents, or nothing if the rule is about something else.
    public static string? RuleName(string rule)
    {
        var match = Regex.Match(rule.Trim(), @"^(?:Agent|Task)(?:\((.*)\))?$");
        return !match.Success ? null : match.Groups[1].Value.Trim() is { Length: > 0 } name ? name : "*";
    }

    // Whether a rule can name this agent. A bracket would end the rule too early, and an empty name or a star would mean every
    // agent.
    public static bool CanBlock(string name) => name.Trim() == name && name is not ("" or "*") && name.IndexOfAny(['(', ')', '"', '\\', '\n', '\r']) < 0;

    // The names of the agents that belong to a project: in ".claude\agents" of the folder and of those above it, up to the one
    // where the Git repository begins. Without a repository, only the folder itself counts.
    private static HashSet<string> ProjectAgents(string claudeFolder, string folder)
    {
        var above = new List<string>();
        for (string? at = folder; !string.IsNullOrEmpty(at); at = Path.GetDirectoryName(at)) above.Add(at);
        int root = Math.Max(0, above.FindIndex(f => Path.Exists(Path.Combine(f, ".git"))));
        // In the user's own folder, ".claude" holds the personal agents.
        return above.Take(root + 1).Select(f => Path.Combine(f, ".claude")).Where(f => !f.Equals(Path.GetFullPath(claudeFolder).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            .SelectMany(f => SkillReader.CommandsIn(Path.Combine(f, "agents"))).Select(f => SkillReader.Header(f).Fields)
            .Where(f => SkillReader.Value(f, "description") != "").Select(f => SkillReader.Value(f, "name")).ToHashSet(StringComparer.Ordinal);
    }

    // Adds whether an agent is blocked, and by whom. "Mine" are the rules of the user in the chosen folder, "ours" those shared in that
    // folder, and "general" those for all projects. Only what the user could take back here can be switched.
    private static Skill WithState(Skill agent, bool inFolder, HashSet<string> mine, HashSet<string> ours, HashSet<string> general)
    {
        string name = agent.Keys[0];
        bool Has(HashSet<string> rules) => rules.Contains(name);
        // A rule for all agents would still count after a change here, so then there is nothing to choose.
        if (mine.Contains("*") || ours.Contains("*") || general.Contains("*"))
            return agent with { State = SkillState.Off, Setting = SkillState.Off, Keys = [], Why = "off, a rule blocks all agents" };
        bool above = Has(ours) || Has(general);
        var setting = above || Has(mine) ? SkillState.Off : SkillState.On;
        agent = agent with { State = setting, Setting = setting, IsOwn = inFolder && Has(mine), Inherited = above ? SkillState.Off : SkillState.On };
        return !inFolder || !above ? agent
            : agent with { Keys = [], IsOwn = false, Why = Has(general) ? "off in all projects" : "off for everyone in this project" };
    }

    // Counts the agents that each folder blocks for itself and, if wanted, notes with each agent which folders block it.
    private static Dictionary<string, int> Compare(IReadOnlyList<string> folders, bool compare, HashSet<string> names, List<Skill> agents, List<string> problems)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (string folder in folders)
        {
            using var own = SkillReader.Json(SkillFolders.OwnFile(folder), problems);
            using var shared = SkillReader.Json(SkillFolders.SharedFile(folder), problems);
            HashSet<string> mine = Blocked(own?.RootElement), ours = Blocked(shared?.RootElement);
            bool all = mine.Contains("*") || ours.Contains("*");
            counts[folder] = names.Count(mine.Contains);
            for (int i = 0; compare && i < agents.Count; i++)
                if (agents[i] is { IsOn: true, Keys: [var name] } && (all || mine.Contains(name) || ours.Contains(name)))
                    agents[i] = agents[i] with { Elsewhere = [.. agents[i].Elsewhere, (folder, SkillState.Off)] };
        }
        return counts;
    }

    // ---------- The groups ----------

    // The user's own agents. Where they came from is what their own header says.
    private static void ReadPersonal(string claudeFolder, List<Skill> agents, List<string> problems)
    {
        foreach (string file in SkillReader.CommandsIn(Path.Combine(claudeFolder, "agents")))
        {
            var (fields, about) = SkillReader.Header(file);
            string name = SkillReader.Value(fields, "name"), source = SkillReader.SourceOf(about);
            // Claude Code takes a file without a name for a note.
            if (name == "") continue;
            string wrong = name.Contains(':') ? "its name contains a colon" : SkillReader.Value(fields, "description") == "" ? "it has no description" : "";
            if (wrong != "") { problems.Add($"Claude Code ignores the agent file {file}, because {wrong}."); continue; }
            var group = source == "" ? SkillGroup.Unknown : SkillGroup.Copied;
            var agent = Describe(new(group, name, "", source, SkillState.On, file) { Author = SkillReader.AuthorOf(fields, about), Keys = CanBlock(name) ? [name] : [] }, fields);
            agents.Add(agent);
        }
        // Claude Code uses only one of several agents of the same name, and does not say which.
        var same = agents.ToLookup(a => a.Name, StringComparer.Ordinal);
        for (int i = 0; i < agents.Count; i++)
            if (same[agents[i].Name].Where(a => a.File != agents[i].File).Select(a => Path.GetFileName(a.File)).ToList() is { Count: > 0 } twins)
                agents[i] = agents[i] with { AlsoIn = $"{string.Join(", ", twins)} (Claude Code uses only one of them)" };
    }

    // The agents that came with plugins. The plugin's name, and that of a folder inside its "agents", belong to their names.
    private static void ReadPlugins(string claudeFolder, string? here, JsonElement[] enabled, List<Skill> agents, List<string> problems)
    {
        foreach (var plugin in SkillReader.Installed(claudeFolder, here, problems, "agents"))
        {
            var off = plugin.Elsewhere ? SkillState.ProjectOnly : SkillReader.IsEnabled(enabled, plugin.Id, plugin.About) ? SkillState.On : SkillState.PluginOff;
            foreach (var (name, file, fields, author) in OfPlugin(plugin))
            {
                string full = $"{plugin.Prefix}:{name}";
                agents.Add(Describe(new(SkillGroup.Plugin, full, "", plugin.Source, off, file) { Author = SkillReader.FirstOf(author, SkillReader.AuthorOf(plugin.About)), Keys = off == SkillState.On && CanBlock(full) ? [full] : [], Setting = off }, fields));
            }
        }
    }

    // The agent files of a plugin: those its description names, else all in its folder "agents".
    internal static IEnumerable<(string Name, string File, Dictionary<string, string> Fields, string Author)> OfPlugin(PluginInstall plugin)
    {
        var named = SkillReader.Texts(SkillReader.Field(plugin.About, "agents"));
        string home = Path.Combine(plugin.Folder, "agents");
        foreach (string file in named.Count > 0 ? named.Select(n => Path.GetFullPath(Path.Combine(plugin.Folder, n))).Where(File.Exists) : SkillReader.CommandsIn(home))
        {
            var (fields, about) = SkillReader.Header(file);
            string name = SkillReader.Value(fields, "name") is { Length: > 0 } given ? given : Path.GetFileNameWithoutExtension(file);
            string inside = named.Count > 0 ? "" : Path.GetDirectoryName(Path.GetRelativePath(home, file))!.Replace('\\', ':');
            yield return (inside == "" ? name : $"{inside}:{name}", file, fields, SkillReader.AuthorOf(fields, about));
        }
    }

    // The agents inside Claude Code have no file. But at the start of a session it notes in the log which agents Claude can
    // start, and which of them are built in. A blocked one is missing there, so it is looked for in older logs. Returns when
    // the newest of these sessions began.
    private static DateTime? ReadBuiltIn(string claudeFolder, List<Skill> agents, HashSet<string> blocked)
    {
        var known = agents.Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
        var missing = blocked.Where(b => b != "*" && !b.Contains(':') && !known.Contains(b)).ToHashSet(StringComparer.Ordinal);
        DateTime? newest = null;
        int lists = 0;
        foreach (string log in SkillReader.NewestLogs(claudeFolder))
        {
            if (lists >= ListsToJoin && missing.Count == 0) break;
            foreach (string line in SkillReader.LinesWith(log, "\"agent_listing_delta\""))
            {
                try
                {
                    using var entry = JsonDocument.Parse(line);
                    var listing = SkillReader.Field(entry.RootElement, "attachment");
                    if (listing.Text("type") != "agent_listing_delta" || !listing.Flag("isInitial")) continue;
                    lists++;
                    newest ??= SkillReader.Field(entry.RootElement, "timestamp") is { ValueKind: JsonValueKind.String } t && t.TryGetDateTime(out var time) ? time.ToLocalTime() : File.GetCreationTime(log);
                    var lines = SkillReader.Texts(SkillReader.Field(listing, "addedLines"));
                    foreach (string name in SkillReader.Texts(SkillReader.Field(listing, "builtInTypes")).Concat(SkillReader.Texts(SkillReader.Field(listing, "builtInPluginTypes"))))
                    {
                        // Beyond the newest lists only the blocked ones are still wanted.
                        if (known.Contains(name) || lists > ListsToJoin && !missing.Contains(name)) continue;
                        known.Add(name);
                        missing.Remove(name);
                        // A line has the form "- name: what it is for (Tools: names)".
                        string text = SkillReader.OneLine(lines.FirstOrDefault(l => l.StartsWith($"- {name}:", StringComparison.Ordinal)) is { } l ? l[(name.Length + 3)..] : "");
                        var tools = Regex.Match(text, @"\s*\(Tools: ([^()]*)\)$");
                        agents.Add(new(SkillGroup.BuiltIn, name, tools.Success ? text[..tools.Index] : text, "Claude Code", SkillState.On, null)
                        {
                            Kind = ExtensionKind.Agents, Keys = CanBlock(name) ? [name] : [], Details = tools.Success ? $"Tools: {(tools.Groups[1].Value == "*" ? "all" : tools.Groups[1].Value.Replace("All tools except", "all except"))}" : "",
                        });
                    }
                    break;
                }
                catch (JsonException) { }
            }
        }
        // A blocked agent that no log names is still listed, or the user could not allow it again here.
        foreach (string name in missing.Where(CanBlock))
        {
            bool builtIn = KnownBuiltIn.Contains(name);
            agents.Add(new(builtIn ? SkillGroup.BuiltIn : SkillGroup.Unknown, name, builtIn ? "" : "Blocked by a rule in the settings, but no agent of this name was found. It may belong to a project or be deleted.",
                builtIn ? "Claude Code" : "", SkillState.On, null) { Kind = ExtensionKind.Agents, Keys = [name] });
        }
        return newest;
    }

    // Adds what an agent is for, its model and its tools.
    private static Skill Describe(Skill agent, Dictionary<string, string> fields)
    {
        // A list from the header as plain words, without brackets and quotation marks.
        static string List(string text) => text.Trim('[', ']').Replace("\"", "").Replace("'", "").Trim();
        string model = SkillReader.Value(fields, "model"), tools = List(SkillReader.Value(fields, "tools")), without = List(SkillReader.Value(fields, "disallowedTools"));
        if (model == "inherit") model = "";
        return agent with
        {
            Kind = ExtensionKind.Agents,
            Description = SkillReader.OneLine(SkillReader.Value(fields, "description")),
            Remark = model,
            Details = $"Model: {(model == "" ? "the same as the session" : model)}\nTools: {(tools != "" ? tools : without != "" ? $"all except {without}" : "all")}",
        };
    }
}
