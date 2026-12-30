// Finds the plugins of Claude Code on this PC, what each one contains and whether it is on. The rules are those of the
// "plugin-report" skill. Installed plugins are read from their files; the rest, such as those built into Claude Code, is only
// known to Claude Code itself (see ClaudePlugins.cs). It changes nothing.
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace VitalSignsStrip.Core;

public static class PluginReader
{
    // The moments at which a plugin can run something by itself, in plain words.
    private static readonly Dictionary<string, string> Moments = new()
    {
        ["SessionStart"] = "a session starts", ["SessionEnd"] = "a session ends", ["UserPromptSubmit"] = "you send a message", ["PreToolUse"] = "before each tool call",
        ["PostToolUse"] = "after each tool call", ["PostToolUseFailure"] = "a tool call fails", ["PermissionRequest"] = "Claude asks for permission",
        ["PermissionDenied"] = "permission is denied", ["Stop"] = "Claude finishes", ["StopFailure"] = "Claude stops on an error", ["SubagentStart"] = "an agent starts",
        ["SubagentStop"] = "an agent finishes", ["Notification"] = "a notification appears", ["PreCompact"] = "before the chat is summarized",
        ["PostCompact"] = "after the chat is summarized", ["Elicitation"] = "a server asks you something",
    };

    // Looks at everything once; call it in the background. "Told" is Claude Code's own list, empty as long as it is not there.
    // With a folder, the states are those of a session started there: its own setting first, then the shared one of the
    // project, then the general one.
    public static SkillReport Read(string claudeFolder, string? folder = null, IReadOnlyList<string>? others = null, IReadOnlyList<ToldPlugin>? told = null)
    {
        var problems = new List<string>();
        var plugins = new List<Skill>();
        using var settings = SkillReader.Json(Path.Combine(claudeFolder, "settings.json"), problems);
        using var own = folder == null ? null : SkillReader.Json(SkillFolders.OwnFile(folder), problems);
        using var shared = folder == null ? null : SkillReader.Json(SkillFolders.SharedFile(folder), problems);
        var enabled = SkillReader.Layers("enabledPlugins", own, shared, settings);
        var defaults = new Dictionary<string, bool>();
        // Built-in plugins for security, such as "Privacy", follow only the settings for all projects, so that a downloaded
        // project can't switch them off (tested with Claude Code 2.1.358).
        var onlyGeneral = (told ?? []).Where(t => t.Id.EndsWith("@builtin") && t.Category == "security").Select(t => t.Id).ToHashSet();
        JsonElement[] For(string id, JsonElement[] layers) => onlyGeneral.Contains(id) ? layers[^1..] : layers;

        foreach (var plugin in SkillReader.Installed(claudeFolder, folder, problems, "contents"))
        {
            defaults[plugin.Id] = SkillReader.Field(plugin.About, "defaultEnabled").ValueKind != JsonValueKind.False;
            plugins.Add(Describe(plugin, told?.FirstOrDefault(t => t.Id == plugin.Id)));
        }
        foreach (var plugin in (told ?? []).Where(t => !defaults.ContainsKey(t.Id)))
        {
            defaults[plugin.Id] = plugin.OnByDefault;
            plugins.Add(Describe(plugin, problems));
        }
        for (int i = 0; i < plugins.Count; i++)
        {
            var p = plugins[i];
            string id = p.Id;
            bool on = On(For(id, enabled), id, defaults[id]), before = On(For(id, enabled[1..]), id, defaults[id]);
            if (folder != null && onlyGeneral.Contains(id)) p = p with { Keys = [], Why = $"{(on ? "on" : "off")}, can only be changed for all projects" };
            if (p.State != SkillState.ProjectOnly) p = p with { State = on ? SkillState.On : SkillState.Off };
            plugins[i] = p with { Setting = on ? SkillState.On : SkillState.Off, Inherited = before ? SkillState.On : SkillState.Off, IsOwn = folder != null && p.Keys.Count > 0 && IsSet(enabled[0], id) };
        }

        // How many settings of its own each folder has and, while all projects are shown, which folders differ.
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (string other in others ?? [])
        {
            using var mine = SkillReader.Json(SkillFolders.OwnFile(other), problems);
            using var ours = SkillReader.Json(SkillFolders.SharedFile(other), problems);
            var there = SkillReader.Layers("enabledPlugins", mine, ours, settings);
            counts[other] = plugins.Count(p => p.Keys.Count > 0 && !onlyGeneral.Contains(p.Id) && IsSet(there[0], p.Id));
            for (int i = 0; folder == null && i < plugins.Count; i++)
                if (plugins[i].Keys.Count > 0 && On(For(plugins[i].Id, there), plugins[i].Id, defaults[plugins[i].Id]) != plugins[i].IsOn)
                    plugins[i] = plugins[i] with { Elsewhere = [.. plugins[i].Elsewhere, (other, plugins[i].IsOn ? SkillState.Off : SkillState.On)] };
        }
        return new(plugins.OrderBy(p => p.Group).ThenBy(p => p.Market, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList(), problems, null, counts);
    }

    // Whether a settings file says anything about a plugin.
    private static bool IsSet(JsonElement enabled, string id) => SkillReader.Field(enabled, id).ValueKind is JsonValueKind.True or JsonValueKind.False;
    // Whether a plugin is on: the first of the files that says something decides, else the plugin's own normal state.
    private static bool On(JsonElement[] enabled, string id, bool otherwise) =>
        enabled.Where(e => IsSet(e, id)).Select(e => (bool?)(SkillReader.Field(e, id).ValueKind == JsonValueKind.True)).FirstOrDefault() ?? otherwise;

    // ---------- What a plugin is ----------

    // A plugin with files, and everything they say about it.
    private static Skill Describe(PluginInstall plugin, ToldPlugin? told, SkillGroup group = SkillGroup.Plugin)
    {
        var about = plugin.About;
        var author = SkillReader.Field(about, "author");
        string name = plugin.Id.Split('@')[0], version = SkillReader.FirstOf(about.Text("version"), plugin.Install.Text("version") is var v && v == "unknown" ? "" : v), scope = plugin.Install.Text("scope");
        var contents = Contents(plugin, out bool runs);
        var lines = new List<string>();
        void Add(string label, string text) { if (text != "") lines.Add($"{label}: {text}"); }
        Add("Problems", string.Join(" ", told?.Errors ?? []));
        Add("Version", version);
        Add("Author", author.ValueKind == JsonValueKind.Object ? author.Text("name") : author.TextValue());
        Add("Installed for", string.Join("; ", plugin.All.Select(For).Where(t => t != "").Distinct()));
        Add("Installed", Day(plugin.Install, "installedAt"));
        Add("Updated", Day(plugin.Install, "lastUpdated"));
        if (plugin.Prefix != name) Add("Its parts start with", plugin.Prefix + ":");
        foreach (var (label, items) in contents) Add(label, string.Join(", ", items));
        // The organization decides about its own plugins, and claude.ai about those from there.
        bool fixedElsewhere = plugin.Elsewhere || scope == "managed" || group == SkillGroup.Synced;
        return new(group, name, SkillReader.OneLine(about.Text("description")), plugin.Source, plugin.Elsewhere ? SkillState.ProjectOnly : SkillState.On,
            Path.Combine(plugin.Folder, ".claude-plugin", "plugin.json") is var file && File.Exists(file) ? file : null)
        {
            Kind = ExtensionKind.Plugins, Id = plugin.Id, Market = plugin.Market, Keys = fixedElsewhere ? [] : [plugin.Id], Details = string.Join("\n", lines), Version = version,
            Why = scope == "managed" ? "set by your organization" : "",
            Remark = string.Join("   ", new[] { version, runs ? "runs by itself" : "", told?.Errors.Count > 0 ? "has problems" : "" }.Where(t => t != "")),
        };
    }

    // For whom one installation is.
    private static string For(JsonElement install) => install.Text("scope") switch
    {
        "user" => "all projects", "project" => $"everyone in {install.Text("projectPath")}", "local" => $"you, in {install.Text("projectPath")}",
        "managed" => "you, by your organization", var other => other,
    };

    // A plugin that only Claude Code knows about: built in, from claude.ai, or loaded from a folder of the user.
    private static Skill Describe(ToldPlugin plugin, List<string> problems)
    {
        string[] parts = plugin.Id.Split('@', 2);
        var group = parts[^1] switch { "builtin" => SkillGroup.BuiltIn, "synced" => SkillGroup.Synced, _ => SkillGroup.Local };
        // One from claude.ai or from a folder of the user has files, which say more.
        string folder = plugin.Entry.Text("installPath");
        if (group != SkillGroup.BuiltIn && folder != "" && Directory.Exists(folder))
        {
            using var manifest = SkillReader.Json(Path.Combine(folder, ".claude-plugin", "plugin.json"), problems);
            var about = manifest?.RootElement.Clone() ?? default;
            var repository = SkillReader.Field(about, "repository");
            string source = SkillReader.FirstOf(repository.ValueKind == JsonValueKind.Object ? repository.Text("url") : repository.TextValue(), about.Text("homepage"), SkillReader.Field(about, "author").Text("url"), folder);
            return Describe(new PluginInstall(plugin.Id, "", folder, about, plugin.Entry, SkillReader.FirstOf(about.Text("name"), parts[0]), source, false, [plugin.Entry]), plugin, group);
        }
        return new(group, plugin.Title == "" ? parts[0] : plugin.Title, plugin.Summary, group == SkillGroup.BuiltIn ? "Claude Code" : "", SkillState.On, null)
        {
            Kind = ExtensionKind.Plugins, Id = plugin.Id, Market = "", Keys = group == SkillGroup.BuiltIn ? [plugin.Id] : [],
            Remark = plugin.Errors.Count > 0 ? "has problems" : "",
            Details = string.Join("\n", new[]
            {
                plugin.Errors.Count > 0 ? "Problems: " + string.Join(" ", plugin.Errors) : "", $"Full name: {plugin.Id}", plugin.Category == "" ? "" : $"Kind: {plugin.Category}",
                group == SkillGroup.BuiltIn ? $"Without a setting of yours it is {(plugin.OnByDefault ? "on" : "off")}" : "",
            }.Where(t => t != "")),
        };
    }

    // A date from the list of installed plugins as text, or an empty text.
    private static string Day(JsonElement install, string field) =>
        SkillReader.Field(install, field) is { ValueKind: JsonValueKind.String } t && t.TryGetDateTime(out var time) ? time.ToLocalTime().ToString("d MMMM yyyy", CultureInfo.GetCultureInfo("en-GB")) : "";

    // Everything a plugin brings along, by kind. "Runs" says whether some of it works without being asked: programs that start
    // at certain moments, and servers. That matters most for whether to trust a plugin.
    private static List<(string Label, List<string> Items)> Contents(PluginInstall plugin, out bool runs)
    {
        var about = plugin.About;
        var files = SkillReader.PluginFiles(plugin.Folder, about).ToLookup(SkillReader.IsSkillFile);
        // The description can give the commands names of its own.
        var named = SkillReader.Field(about, "commands");
        var commands = named.ValueKind == JsonValueKind.Object ? SkillReader.Fields(named).Select(c => c.Name) : files[false].Select(SkillReader.FolderName);
        string NameOf(string file) => SkillReader.Value(SkillReader.Header(file).Fields, "name") is { Length: > 0 } n ? n : SkillReader.FolderName(file);
        List<string> actions = [], servers = [], languages = [], other = [];
        foreach (var part in Parts(plugin.Folder, Path.Combine("hooks", "hooks.json"), SkillReader.Field(about, "hooks")))
        {
            // A plugin can also bring a "mod", which adds to the interface or the behaviour of Claude Code.
            if (SkillReader.Field(part, "modules").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.False)) actions.Add("always, it changes Claude Code itself (mod)");
            var events = SkillReader.Field(part, "hooks");
            actions.AddRange(SkillReader.Fields(events.ValueKind == JsonValueKind.Object ? events : part).Select(e => e.Name)
                .Where(n => events.ValueKind == JsonValueKind.Object || Moments.ContainsKey(n)).Select(n => Moments.GetValueOrDefault(n, n)));
        }
        foreach (var part in Parts(plugin.Folder, ".mcp.json", SkillReader.Field(about, "mcpServers")))
            servers.AddRange(SkillReader.Fields(SkillReader.Field(part, "mcpServers") is { ValueKind: JsonValueKind.Object } inside ? inside : part).Select(s => s.Name));
        foreach (var part in Parts(plugin.Folder, ".lsp.json", SkillReader.Field(about, "lspServers"))) languages.AddRange(SkillReader.Fields(part).Select(s => s.Name));
        foreach (var (field, folder, label) in new[] { ("outputStyles", "output-styles", "output styles"), ("themes", "themes", "themes"), ("monitors", "monitors", "monitors"), ("workflows", "workflows", "workflows"), ("", "bin", "command-line programs"), ("channels", "", "message channels") })
            if (field != "" && (SkillReader.Field(about, field).ValueKind != JsonValueKind.Undefined || SkillReader.Field(SkillReader.Field(about, "experimental"), field).ValueKind != JsonValueKind.Undefined)
                || folder != "" && Directory.Exists(Path.Combine(plugin.Folder, folder))) other.Add(label);
        runs = actions.Count + servers.Count > 0;
        return
        [
            ("Skills", files[true].Select(NameOf).Distinct().Order().ToList()), ("Commands", commands.Distinct().Order().ToList()),
            ("Agents", AgentReader.OfPlugin(plugin).Select(a => a.Name).Order().ToList()), ("Runs by itself when", actions.Distinct().ToList()),
            ("Servers (MCP), which run by themselves", servers.Distinct().ToList()), ("Language servers", languages.Distinct().ToList()), ("Other", other),
        ];
    }

    // Settings that can be in a usual file, in the plugin's description itself, or in a file that the description names.
    private static List<JsonElement> Parts(string folder, string usual, JsonElement named)
    {
        var parts = new List<JsonElement>();
        void Load(string file)
        {
            using var document = SkillReader.Json(file, []);
            if (document != null) parts.Add(document.RootElement.Clone());
        }
        Load(Path.Combine(folder, usual));
        foreach (var item in named.ValueKind == JsonValueKind.Array ? named.EnumerateArray().ToArray() : [named])
            if (item.ValueKind == JsonValueKind.Object) parts.Add(item);
            else if (item.TextValue() is { Length: > 0 } file) Load(Path.Combine(folder, file));
        return parts;
    }
}
