// Finds the MCP servers that Claude Code can use on this PC: programs and websites that give Claude more tools. It says where each
// came from, whether it is on, what it adds to a session, how often it was used and what is wrong with it. It only reads: Claude
// Code's settings and lists, the project files ".mcp.json", and the beginning of session logs. The settings of a server can hold
// passwords and keys. Of those, only its name, the name of its website and the command are looked at, and the command is only used
// to find its running copies. All rules here were tested with Claude Code 2.1.358.
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VitalSignsStrip.Core;

// The calls of servers in the last 30 days, and the first day with any call that was ever noted.
public sealed record ServerCalls(DateOnly? Since, IReadOnlyList<CallRow> Rows);

public static class McpReader
{
    // How many of the newest sessions are searched for servers that no list names, such as those inside Claude Code.
    private const int SessionsToJoin = 5;

    // The servers that are part of Claude Code, with what they are for. Their own words are instructions for Claude, not for people.
    private static readonly Dictionary<string, string> KnownBuiltIn = new()
    {
        ["claude-in-chrome"] = "Lets Claude work in your Chrome browser", ["claude-artifacts"] = "Lets Claude publish and change pages (artifacts) on claude.ai",
        ["claude-code-remote"] = "Lets Claude look at your sessions in the cloud", ["computer-use"] = "Lets Claude see the screen and use the mouse and keyboard",
        ["ide"] = "Connects Claude Code with an open code editor",
    };

    // A server as it was found. "Command" and "Arguments" are those of a server that runs on this PC, and "Host" is the website of one
    // that runs elsewhere. "Fixed" and "Why" say what decides about it apart from the rules, if anything.
    private sealed record Server(string Name, SkillGroup Group)
    {
        public string Command { get; init; } = "";
        public IReadOnlyList<string> Arguments { get; init; } = [];
        public string Address { get; init; } = "";
        public string Host => Uri.TryCreate(Address, UriKind.Absolute, out var address) ? address.Host : "";
        public string Author { get; init; } = "";
        public string? File { get; init; }
        public SkillState? Fixed { get; init; }
        public string Why { get; init; } = "";
        // False if the settings can't name it, because its exact name is not known.
        public bool HasName { get; init; } = true;
    }

    // What the logs say about a server: its tools with the room their names take, what it tells Claude at the start, and why it
    // did not connect in the newest session that tried.
    private sealed class Notes
    {
        public Dictionary<string, int> Tools = [];
        public string About = "";
        public bool InFull;
        public string? Failure;
    }

    // Looks at everything once; call it in the background. With a folder, the states are those of a session started there. A
    // server is switched off by an entry under "deniedMcpServers", and such an entry in any of the settings counts. So a folder can
    // switch a server off for itself, but not on again. "Calls", "wrong" (the answer of McpCheck) and "running" are shown if they are there.
    public static SkillReport Read(string claudeFolder, string? folder = null, IReadOnlyList<string>? others = null,
        ServerCalls? calls = null, IReadOnlyDictionary<string, string>? wrong = null, RunningServers? running = null)
    {
        var problems = new List<string>();
        using var settings = SkillReader.Json(Path.Combine(claudeFolder, "settings.json"), problems);
        using var own = folder == null ? null : SkillReader.Json(SkillFolders.OwnFile(folder), problems);
        using var shared = folder == null ? null : SkillReader.Json(SkillFolders.SharedFile(folder), problems);
        using var state = SkillReader.Json(SkillReader.StateFile(claudeFolder), problems);
        using var signIns = SkillReader.Json(Path.Combine(claudeFolder, "mcp-needs-auth-cache.json"), []);
        JsonElement?[] layers = [own?.RootElement, shared?.RootElement, settings?.RootElement];
        var rules = layers.Select(Denied).ToArray();

        var servers = Configured(claudeFolder, folder, state?.RootElement, layers, problems);
        var notes = ReadLogs(claudeFolder, state?.RootElement, servers, [.. rules.SelectMany(r => r.Names)], out var from);
        // A blocked server that nothing else names is still listed, or the user could not allow it again here.
        foreach (string name in rules.SelectMany(r => r.Names).Where(n => !servers.Any(s => s.Name == n)).Distinct().ToList()) servers.Add(new(name, GroupOf(name)));

        var use = Uses(calls, servers);
        var found = new List<Skill>();
        foreach (var server in servers)
        {
            var about = notes.GetValueOrDefault(server.Name) ?? new();
            var one = Describe(server, about, use.GetValueOrDefault(server.Name) ?? [], calls, running);
            one = WithState(one, server, folder != null, rules);
            string? said = wrong?.GetValueOrDefault(server.Name);
            string problem = said != null ? said
                : about.Tools.Count == 0 && SkillReader.Field(signIns?.RootElement, server.Name).ValueKind == JsonValueKind.Object ? McpCheck.SignIn
                : about.Failure == null ? "" : "did not connect in the last session" + McpCheck.Because(about.Failure);
            found.Add(one with { Problem = one.IsOn ? problem : "", Remark = Joined(one.Remark, said == "" && one.IsOn ? "connected" : "") });
        }
        var counts = Compare(others ?? [], folder == null, state?.RootElement, found, problems);
        return new(found.OrderBy(s => s.Group).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList(), problems, from, counts);
    }

    // The form in which a server's name is part of the names of its tools: "claude.ai Slack" becomes "claude_ai_Slack".
    public static string KeyOf(string server) => Regex.Replace(server, "[^A-Za-z0-9_-]", "_");

    // Splits the name of a tool, "mcp__server__tool". A server's name can contain "__" itself, so the known ones are tried first.
    public static (string Server, string Tool)? Split(string tool, IEnumerable<string> known)
    {
        if (!tool.StartsWith("mcp__", StringComparison.Ordinal)) return null;
        string rest = tool[5..];
        if (known.Where(k => rest.StartsWith(k + "__", StringComparison.Ordinal)).MaxBy(k => k.Length) is { } key) return (key, rest[(key.Length + 2)..]);
        int end = rest.IndexOf("__", StringComparison.Ordinal);
        return end <= 0 ? null : (rest[..end], rest[(end + 2)..]);
    }

    // ---------- The rules that block servers ----------

    // What one settings file blocks: servers by their name, by their command or by their address.
    private sealed record Rules(HashSet<string> Names, List<List<string>> Commands, List<string> Addresses);

    // Reads these rules.
    private static Rules Denied(JsonElement? settings)
    {
        var rules = new Rules(new(StringComparer.Ordinal), [], []);
        var list = SkillReader.Field(settings, "deniedMcpServers");
        if (list.ValueKind != JsonValueKind.Array) return rules;
        foreach (var rule in list.EnumerateArray())
        {
            if (rule.Text("serverName") is { Length: > 0 } name && CanBlock(name)) rules.Names.Add(name);
            if (rule.Text("serverUrl") is { Length: > 0 } address) rules.Addresses.Add("^" + Regex.Escape(address).Replace(@"\*", ".*") + "$");
            if (SkillReader.Field(rule, "serverCommand") is { ValueKind: JsonValueKind.Array } command) rules.Commands.Add(SkillReader.Texts(command));
        }
        return rules;
    }

    // Whether a rule can name this server. Claude Code refuses a name that begins or ends with a space.
    public static bool CanBlock(string name) => name != "" && name.Trim() == name && !name.Any(char.IsControl);

    // Adds whether a server is on, and what decides that. The rules are those of the user for the chosen folder, those shared in the
    // folder, and those for all projects. Only what the user could take back here can be switched.
    private static Skill WithState(Skill skill, Server server, bool inFolder, Rules[] rules)
    {
        if (server.Fixed is { } state) return skill with { State = state, Setting = state, Keys = [], Why = server.Why };
        List<string> command = [server.Command, .. server.Arguments];
        if (rules.Any(r => server.Address != "" && r.Addresses.Any(a => Regex.IsMatch(server.Address, a, RegexOptions.IgnoreCase)) || server.Command != "" && r.Commands.Any(command.SequenceEqual)))
            return skill with { State = SkillState.Off, Setting = SkillState.Off, Keys = [], Why = "off, a rule blocks its address or command" };
        bool Has(int layer) => rules[layer].Names.Contains(server.Name);
        bool above = Has(1) || Has(2);
        var setting = above || Has(0) ? SkillState.Off : SkillState.On;
        // One that still has to be approved is not used yet, but it can already be switched off.
        skill = skill with { State = server.Why != "" ? SkillState.Off : setting, Setting = setting, Why = setting == SkillState.On ? server.Why : "", IsOwn = inFolder && Has(0), Inherited = above ? SkillState.Off : SkillState.On };
        return !inFolder || !above ? skill : skill with { Keys = [], IsOwn = false, Why = Has(2) ? "off in all projects" : "off for everyone in this project" };
    }

    // Counts the servers that each folder blocks for itself and, if wanted, notes with each server which folders switch it off: by
    // such a rule, or with "/mcp" in a session, which Claude Code notes elsewhere.
    private static Dictionary<string, int> Compare(IReadOnlyList<string> folders, bool compare, JsonElement? state, List<Skill> servers, List<string> problems)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var off = new List<(string Folder, HashSet<string> Names)>();
        foreach (string folder in folders)
        {
            using var own = SkillReader.Json(SkillFolders.OwnFile(folder), problems);
            using var shared = SkillReader.Json(SkillFolders.SharedFile(folder), problems);
            var mine = Denied(own?.RootElement).Names;
            counts[folder] = servers.Count(s => mine.Contains(s.Id));
            off.Add((folder, [.. mine, .. Denied(shared?.RootElement).Names]));
        }
        if (!compare) return counts;
        foreach (var project in SkillReader.Fields(SkillReader.Field(state, "projects")))
            if (SkillReader.Texts(SkillReader.Field(project.Value, "disabledMcpServers")) is { Count: > 0 } names && Path.GetFullPath(project.Name) is var folder && Directory.Exists(folder))
                off.Add((folder, [.. names]));
        for (int i = 0; i < servers.Count; i++)
            if (servers[i].IsOn)
                servers[i] = servers[i] with { Elsewhere = off.Where(o => o.Names.Contains(servers[i].Id)).Select(o => o.Folder).Distinct(StringComparer.OrdinalIgnoreCase).Select(f => (f, SkillState.Off)).ToList() };
        return counts;
    }

    // ---------- Where servers are set up ----------

    // All servers that Claude Code's lists name. If several have the same name, it uses the first of these places: the user's own for
    // the folder, the project's, and the user's for all projects.
    private static List<Server> Configured(string claudeFolder, string? folder, JsonElement? state, JsonElement?[] layers, List<string> problems)
    {
        var servers = new List<Server>();
        void Add(Server server) { if (!servers.Any(s => s.Name == server.Name)) servers.Add(server); }
        // What was switched off with "/mcp" in a session of this folder. Claude Code notes that where the app never writes.
        var project = ProjectIn(state, folder);
        var offHere = SkillReader.Texts(SkillReader.Field(project, "disabledMcpServers"));
        if (folder != null)
        {
            foreach (var s in SkillReader.Fields(SkillReader.Field(project, "mcpServers"))) Add(FromSettings(s, SkillGroup.Local));
            // Servers of a project are only used after the user has agreed once.
            bool all = SkillReader.Field(project, "enableAllProjectMcpServers").ValueKind == JsonValueKind.True || layers.Any(l => SkillReader.Field(l, "enableAllProjectMcpServers").ValueKind == JsonValueKind.True);
            List<string> Named(string list) => [.. SkillReader.Texts(SkillReader.Field(project, list)), .. layers.SelectMany(l => SkillReader.Texts(SkillReader.Field(l, list)))];
            List<string> approved = Named("enabledMcpjsonServers"), rejected = Named("disabledMcpjsonServers");
            foreach (var (name, about, file) in OfProject(folder, problems))
                Add(FromSettings(about, SkillGroup.Local) with
                {
                    File = file, Fixed = rejected.Contains(name) ? SkillState.Off : null,
                    Why = rejected.Contains(name) ? "you rejected it for this project" : all || approved.Contains(name) ? "" : "waits for your approval",
                });
        }
        foreach (var s in SkillReader.Fields(SkillReader.Field(state, "mcpServers"))) Add(FromSettings(s, SkillGroup.Added));
        var enabled = layers.Select(l => SkillReader.Field(l, "enabledPlugins")).ToArray();
        foreach (var plugin in SkillReader.Installed(claudeFolder, folder, [], "servers"))
        {
            SkillState? off = plugin.Elsewhere ? SkillState.ProjectOnly : SkillReader.IsEnabled(enabled, plugin.Id, plugin.About) ? null : SkillState.PluginOff;
            foreach (var part in PluginReader.Parts(plugin.Folder, ".mcp.json", SkillReader.Field(plugin.About, "mcpServers")))
                foreach (var s in SkillReader.Fields(SkillReader.Field(part, "mcpServers") is { ValueKind: JsonValueKind.Object } inside ? inside : part))
                {
                    var server = FromSettings(s, SkillGroup.Plugin);
                    Add(server with { Name = $"plugin:{plugin.Prefix}:{s.Name}", Author = SkillReader.FirstOf(server.Author, SkillReader.AuthorOf(plugin.About)), Fixed = off });
                }
        }
        // The names of all connectors of the claude.ai account that were ever connected here.
        bool noConnectors = layers.Any(l => SkillReader.Field(l, "disableClaudeAiConnectors").ValueKind == JsonValueKind.True);
        foreach (string name in SkillReader.Texts(SkillReader.Field(state, "claudeAiMcpEverConnected")))
            Add(new(name, SkillGroup.Synced) { Fixed = noConnectors ? SkillState.Off : null, Why = noConnectors ? "off, the settings switch off all connectors of claude.ai" : "" });
        for (int i = 0; i < servers.Count; i++)
            if (servers[i].Fixed == null && offHere.Contains(servers[i].Name)) servers[i] = servers[i] with { Fixed = SkillState.Off, Why = OffBySession };
        return servers;
    }

    private const string OffBySession = "off in this folder, /mcp in a session changes that";

    // A server from its settings. Nothing but the command, the address and the author is taken from them.
    private static Server FromSettings(JsonProperty server, SkillGroup group) => new(server.Name, group)
    {
        Command = server.Value.Text("command"), Arguments = SkillReader.Texts(SkillReader.Field(server.Value, "args")), Address = server.Value.Text("url"), Author = SkillReader.AuthorOf(server.Value),
    };

    // What Claude Code notes about the project a folder belongs to. That is the main folder of its Git repository, or else the folder itself.
    private static JsonElement ProjectIn(JsonElement? state, string? folder)
    {
        if (folder == null) return default;
        static string Plain(string path) => path.Replace('/', '\\').TrimEnd('\\');
        string wanted = Plain(SkillFolders.Repository(folder) ?? folder);
        return SkillReader.Fields(SkillReader.Field(state, "projects")).FirstOrDefault(p => Plain(p.Name).Equals(wanted, StringComparison.OrdinalIgnoreCase)) is { Value.ValueKind: JsonValueKind.Object } found ? found.Value : default;
    }

    // The servers that a project brings along, in the file ".mcp.json" of the folder and of all those above it.
    private static List<(string Name, JsonProperty About, string File)> OfProject(string folder, List<string> problems)
    {
        var found = new List<(string, JsonProperty, string)>();
        for (string? at = folder; !string.IsNullOrEmpty(at); at = Path.GetDirectoryName(at))
        {
            string file = Path.Combine(at, ".mcp.json");
            using var list = SkillReader.Json(file, problems);
            if (list != null) foreach (var s in SkillReader.Fields(SkillReader.Field(list.RootElement.Clone(), "mcpServers"))) found.Add((s.Name, s, file));
        }
        return found;
    }

    // ---------- What the logs say ----------

    // Goes through the newest logs until every server on the list was found in one, and adds those that no list names: at the start of
    // a session, Claude Code notes there which tools each server has. Returns when the newest of these sessions began.
    private static Dictionary<string, Notes> ReadLogs(string claudeFolder, JsonElement? state, List<Server> servers, HashSet<string> blocked, out DateTime? newest)
    {
        var all = new Dictionary<string, Notes>();
        newest = null;
        var wanted = servers.Where(s => s.Fixed == null).Select(s => s.Name).Concat(blocked).ToHashSet();
        int sessions = 0;
        foreach (string log in SkillReader.NewestLogs(claudeFolder))
        {
            if (sessions >= SessionsToJoin && wanted.All(w => all.TryGetValue(w, out var known) && known.Tools.Count > 0)) break;
            var (from, folder, isTerminal, found) = ReadLog(log, servers.Select(s => s.Name).Concat(blocked).Concat(KnownBuiltIn.Keys));
            if (found.Count == 0) continue;
            sessions++;
            newest ??= from ?? File.GetCreationTime(log);
            foreach (var (name, notes) in found)
            {
                // The newest session counts. If it could not connect, an older one still knows the tools.
                if (all.TryGetValue(name, out var known))
                {
                    if (known.Tools.Count == 0) (known.Tools, known.About, known.InFull) = (notes.Tools, notes.About, notes.InFull);
                    continue;
                }
                if (!servers.Any(s => s.Name == name))
                {
                    var group = GroupOf(name);
                    // Of sessions that other programs start, such as the desktop app, only the servers of Claude Code itself are of interest.
                    if (sessions > SessionsToJoin && !blocked.Contains(name) || group == SkillGroup.Unknown && (!isTerminal || IsOfProject(folder, name, state))) continue;
                    // The exact name of these two kinds can't be told from the names of their tools.
                    servers.Add(new(name, group) { HasName = !name.StartsWith("plugin_", StringComparison.Ordinal) && !name.StartsWith("claude_ai_", StringComparison.Ordinal) });
                }
                all[name] = notes;
            }
        }
        return all;
    }

    // Reads the beginning of one log: when and in which folder the session began, whether in a terminal, and what it says about each server.
    private static (DateTime? From, string Folder, bool IsTerminal, Dictionary<string, Notes> Servers) ReadLog(string log, IEnumerable<string> names)
    {
        // The names of servers by the form they have in the names of tools.
        var byKey = new Dictionary<string, string>();
        foreach (string name in names) byKey.TryAdd(KeyOf(name), name);
        var tools = new Dictionary<string, (int Letters, int Line)>();
        var texts = new Dictionary<string, string>();
        var failed = new Dictionary<string, (string Reason, int Line)>();
        var inFull = new HashSet<string>();
        DateTime? from = null;
        string folder = "";
        bool isTerminal = true;
        int number = 0;
        foreach (string line in SkillReader.LinesWith(log, "\"deferred_tools_delta\"", "\"mcp_instructions_delta\"", "\"prompt_snapshot\""))
        {
            number++;
            try
            {
                using var entry = JsonDocument.Parse(line);
                var said = SkillReader.Field(entry.RootElement, "attachment");
                switch (said.Text("type"))
                {
                    // Tools that came and went. Their full descriptions are only loaded when they are needed.
                    case "deferred_tools_delta":
                        if (from == null)
                        {
                            from = SkillReader.Field(entry.RootElement, "timestamp") is { ValueKind: JsonValueKind.String } t && t.TryGetDateTime(out var time) ? time.ToLocalTime() : null;
                            folder = entry.RootElement.Text("cwd");
                            isTerminal = entry.RootElement.Text("entrypoint") is "" or "cli";
                        }
                        List<string> added = SkillReader.Texts(SkillReader.Field(said, "addedNames")), lines = SkillReader.Texts(SkillReader.Field(said, "addedLines"));
                        for (int i = 0; i < added.Count; i++)
                            if (added[i].StartsWith("mcp__", StringComparison.Ordinal)) tools[added[i]] = ((lines.Count == added.Count ? lines[i] : added[i]).Length, number);
                        foreach (string gone in SkillReader.Texts(SkillReader.Field(said, "removedNames"))) tools.Remove(gone);
                        inFull.UnionWith(SkillReader.Texts(SkillReader.Field(said, "surfacedNames")));
                        if (SkillReader.Field(said, "failedMcpServers") is { ValueKind: JsonValueKind.Array } failures)
                            foreach (var one in failures.EnumerateArray())
                                if (one.Text("name") is { Length: > 0 } name) failed[name] = ($"{one.Text("errorCode")} {one.Text("error")}", number);
                        break;
                    // What each server tells Claude about itself.
                    case "mcp_instructions_delta":
                        foreach (var (name, text) in SkillReader.Texts(SkillReader.Field(said, "addedNames")).Zip(SkillReader.Texts(SkillReader.Field(said, "addedBlocks")))) texts[name] = text;
                        break;
                    // The tools whose descriptions are there from the start. The lists above can leave them out.
                    case "prompt_snapshot":
                        foreach (string tool in SkillReader.Texts(SkillReader.Field(said, "leadingTools")).Where(t => t.StartsWith("mcp__", StringComparison.Ordinal)))
                        {
                            inFull.Add(tool);
                            tools.TryAdd(tool, (0, number));
                        }
                        break;
                }
            }
            catch (JsonException) { }
        }
        foreach (string name in texts.Keys.Concat(failed.Keys)) byKey[KeyOf(name)] = name;

        var servers = new Dictionary<string, Notes>();
        Notes Of(string name) => servers.TryGetValue(name, out var notes) ? notes : servers[name] = new();
        foreach (var (tool, (letters, line)) in tools)
        {
            if (Split(tool, byKey.Keys) is not { } parts) continue;
            string name = byKey.GetValueOrDefault(parts.Server, parts.Server);
            Of(name).Tools[parts.Tool] = letters;
            Of(name).InFull |= inFull.Contains(tool);
            // It connected after all.
            if (failed.TryGetValue(name, out var before) && before.Line < line) failed.Remove(name);
        }
        foreach (var (name, text) in texts) if (servers.TryGetValue(name, out var notes)) notes.About = text;
        foreach (var (name, (reason, _)) in failed) Of(name).Failure = reason;
        return (from, folder, isTerminal, servers);
    }

    // Whether a server was only there because the session ran in a certain project.
    private static bool IsOfProject(string folder, string name, JsonElement? state) =>
        folder != "" && (SkillReader.Field(SkillReader.Field(ProjectIn(state, folder), "mcpServers"), name).ValueKind == JsonValueKind.Object || OfProject(folder, []).Any(s => s.Name == name));

    // To which group a server belongs that no list names. Claude Code begins the names of most of its own servers with "claude-".
    private static SkillGroup GroupOf(string name) =>
        name.StartsWith("plugin:", StringComparison.Ordinal) || name.StartsWith("plugin_", StringComparison.Ordinal) ? SkillGroup.Plugin
        : name.StartsWith("claude.ai ", StringComparison.Ordinal) || name.StartsWith("claude_ai_", StringComparison.Ordinal) ? SkillGroup.Synced
        : KnownBuiltIn.ContainsKey(name) || name.StartsWith("claude-", StringComparison.Ordinal) ? SkillGroup.BuiltIn : SkillGroup.Unknown;

    // ---------- What is shown about a server ----------

    // The calls by server.
    private static Dictionary<string, List<(string Tool, CallRow Row)>> Uses(ServerCalls? calls, List<Server> servers)
    {
        var byKey = servers.GroupBy(s => KeyOf(s.Name)).ToDictionary(g => g.Key, g => g.First().Name);
        var use = new Dictionary<string, List<(string, CallRow)>>();
        foreach (var row in calls?.Rows ?? [])
            if (Split(row.Tool, byKey.Keys) is { } parts && byKey.TryGetValue(parts.Server, out string? name))
            {
                if (!use.TryGetValue(name, out var rows)) use[name] = rows = [];
                rows.Add((parts.Tool, row));
            }
        return use;
    }

    // Puts everything known about a server into the form the view shows.
    private static Skill Describe(Server server, Notes notes, List<(string Tool, CallRow Row)> use, ServerCalls? calls, RunningServers? running)
    {
        // "plugin:team:docs" is shown as "team:docs", and "claude.ai Slack" as "Slack": the group says the rest.
        string shown = server.Group switch
        {
            SkillGroup.Plugin when server.Name.StartsWith("plugin:", StringComparison.Ordinal) => server.Name[7..],
            SkillGroup.Synced when server.Name.StartsWith("claude.ai ", StringComparison.Ordinal) => server.Name[10..], _ => server.Name,
        };
        // Four letters are about one token.
        int tokens = (int)Math.Round((notes.Tools.Values.Sum() + notes.About.Length) / 40.0) * 10;
        var (count, memory) = running != null && server.Command != "" ? running.Of(server.Command, server.Arguments) : (0, 0);
        string copies = count == 0 ? "" : $"{count} running, {Math.Max(1, memory >> 20):N0} MB";
        string size = notes.Tools.Count == 0 ? "" : tokens == 0 ? "" : $"~{tokens:N0}{(notes.InFull ? "+" : "")} tokens";

        var lines = new List<string>();
        void Add(string label, string text) { if (text != "") lines.Add(label == "" ? text : $"{label}: {text}"); }
        Add("", server.Command != "" ? "Runs on this PC. Every session starts its own copy." : server.Host != "" ? $"Runs online, at {server.Host}" : "");
        Add("Running now", copies == "" ? "" : $"{(count == 1 ? "1 copy" : $"{count} copies")}, {Math.Max(1, memory >> 20):N0} MB of memory");
        Add($"Tools ({notes.Tools.Count})", string.Join(", ", notes.Tools.Keys.Order(StringComparer.OrdinalIgnoreCase)));
        Add("Adds to the start of every session", size == "" ? "" : $"about {tokens:N0} tokens{(notes.InFull ? ", and more for the tools whose descriptions are loaded from the start" : "")} (estimate)");
        if (calls != null)
        {
            string since = calls.Since is { } first && first.DayNumber > DateOnly.FromDateTime(DateTime.Now).DayNumber - SkillReader.LongUnused ? $"since {first.ToString("d MMMM", System.Globalization.CultureInfo.GetCultureInfo("en-GB"))}" : "in the last 30 days";
            Add($"Calls {since}", use.Sum(u => u.Row.Calls).ToString("N0"));
            Add("Most used", string.Join(", ", use.GroupBy(u => u.Tool).Select(g => (Tool: g.Key, Calls: g.Sum(u => u.Row.Calls))).OrderByDescending(t => t.Calls).ThenBy(t => t.Tool, StringComparer.Ordinal).Take(5).Select(t => $"{t.Tool} {t.Calls:N0}")));
        }
        if (server.Name == "claude-artifacts") Add("", "While it is off, Claude may still publish pages with another tool of its own.");
        if (notes.Failure is { } failure && Regex.Replace(failure, @"\w+://\S+", "(address)").Trim() is { Length: > 0 } words) Add("Claude Code's message", words.Length > 200 ? words[..199] + "…" : words);
        string what = KnownBuiltIn.GetValueOrDefault(server.Name) ?? ForPeople(notes.About);
        if (what == "" && server.Group == SkillGroup.Unknown)
            what = notes.Tools.Count > 0 || notes.Failure != null ? "A recent session had it, but it was not added for all projects. It may belong to one project or be deleted." : "Blocked in the settings, but no server of this name was found. It may belong to a project or be deleted.";
        return new(server.Group, shown, what, server.Host, SkillState.On, server.File)
        {
            Kind = ExtensionKind.Servers, Author = server.Author, Id = server.Name, Keys = server.HasName && CanBlock(server.Name) ? [server.Name] : [], Details = string.Join("\n", lines),
            Remark = Joined(notes.Tools.Count == 0 ? "" : notes.Tools.Count == 1 ? "1 tool" : $"{notes.Tools.Count} tools", size, copies),
            UseKnown = calls != null, LastUsed = use.Count == 0 ? null : use.Max(u => u.Row.Day).ToDateTime(TimeOnly.MinValue),
            KnownSince = calls?.Since?.ToDateTime(TimeOnly.MinValue),
        };
    }

    // The beginning of what a server tells Claude about itself, without headings and marks. That is the best description there is.
    private static string ForPeople(string text)
    {
        var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l != "" && !l.StartsWith('#'));
        string plain = SkillReader.OneLine(string.Join(" ", lines).Replace("**", "").Replace("`", ""));
        return plain.Length <= 300 ? plain : plain[..plain.LastIndexOf(' ', 299)] + " …";
    }

    // Short remarks, one behind the other.
    private static string Joined(params string[] parts) => string.Join("   ", parts.Where(p => p != ""));
}
