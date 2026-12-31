// Finds the skills Claude Code has on this PC, where each came from and whether it is switched on. It only reads: the skill
// folders, Claude Code's settings and lists of plugins, its record of when each skill was last used, and the beginning of a
// session log. The rules are those of the
// "skill-report" skill; no script and no question to Claude is needed.
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VitalSignsStrip.Core;

// What extends Claude Code. All four are shown by the same view and described by the same record "Skill". "Servers" are MCP
// servers.
public enum ExtensionKind { Skills, Agents, Plugins, Servers }

// Where a skill, agent, plugin or server came from ("Mine": see SkillReport.ForAuthor), in the order in which the groups are shown. "Local" is only for plugins that
// are loaded from a folder of the user, and for servers that were added for the chosen folder. "Added" is only for servers that
// were added for all projects.
public enum SkillGroup { Mine, Copied, Added, Unknown, Plugin, Synced, Local, BuiltIn }

// Whether and by whom a skill can be used. The last two are only for skills of plugins: the whole plugin is off, or it is
// installed for one project only.
public enum SkillState { On, NameOnly, TypedOnly, ClaudeOnly, Off, PluginOff, ProjectOnly }

// One skill, agent, plugin or server, with everything the view shows about it.
public sealed record Skill(SkillGroup Group, string Name, string Description, string Source, SkillState State, string? File)
{
    public ExtensionKind Kind { get; init; }
    // Who made it, as its own metadata says or else that of the plugin it came with. Empty if nobody is named.
    public string Author { get; init; } = "";
    // Only for plugins and servers: the full name. Only for plugins: the marketplace it came from, and the version.
    public string Id { get; init; } = "";
    public string Market { get; init; } = "";
    public string Version { get; init; } = "";
    // A short remark behind the name, more lines for the note at the information icon, and, if something unusual decides
    // about the state, what that is.
    public string Remark { get; init; } = "";
    public string Details { get; init; } = "";
    public string Why { get; init; } = "";
    // The names under which Claude Code's settings know the skill, the usual one first. Empty if it can't be switched here.
    public IReadOnlyList<string> Keys { get; init; } = [];
    // What Claude Code's settings say about it where the view looks: on, name only, only when typed, or off. The state can be narrower than that,
    // because the skill's own header can also say who may start it.
    public SkillState Setting { get; init; }
    // Whether the chosen folder has a setting of its own for the skill, and what would count without it.
    public bool IsOwn { get; init; }
    public SkillState Inherited { get; init; }
    // While all projects are shown: the folders that treat the skill differently, and how.
    public IReadOnlyList<(string Folder, SkillState Setting)> Elsewhere { get; init; } = [];
    // Where else there is a skill of the same name, or an empty text.
    public string AlsoIn { get; init; } = "";
    // When Claude or the user last used the skill, or nothing if no use is recorded. "UseKnown" says whether there is a record
    // at all: without one, nothing can be said. Only for skills and servers.
    public DateTime? LastUsed { get; init; }
    public bool UseKnown { get; init; }
    // The day on which the record begins, if that is known. Before it, there may have been uses that nobody noted.
    public DateTime? KnownSince { get; init; }
    // Only for servers: what went wrong with it, in plain words, or an empty text.
    public string Problem { get; init; } = "";
    public bool IsOn => State is SkillState.On or SkillState.NameOnly or SkillState.TypedOnly or SkillState.ClaudeOnly;
}

// What was found, what could not be read (in plain words), and when the session began whose log named the built-in skills.
// "Own" says how many settings of its own each of the folders has that were asked about, counting only skills that can be changed.
public sealed record SkillReport(IReadOnlyList<Skill> Skills, IReadOnlyList<string> Problems, DateTime? BuiltInFrom, IReadOnlyDictionary<string, int> Own)
{
    // Puts everything made by this author into the group "Created by me", whatever group it was in. What names another author
    // comes from others, also if it names no source. Nothing else decides, so without a name nothing is the user's own.
    public SkillReport ForAuthor(string me)
    {
        SkillGroup GroupOf(Skill s) => SkillReader.IsSame(s.Author, me) ? SkillGroup.Mine : s.Group == SkillGroup.Unknown && s.Author != "" ? SkillGroup.Copied : s.Group;
        return this with
        {
            Skills = Skills.Select(s => s with { Group = GroupOf(s) }).OrderBy(s => s.Group).ThenBy(s => s.Group == SkillGroup.Mine ? "" : s.Market, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList(),
        };
    }
}

// A plugin on the disk: its full name, the marketplace, its folder, what its own description and Claude Code's list say about
// it, the name its parts begin with, its address, and whether it was installed only for other projects. "All" is every
// installation of the same plugin, if it was installed more than once.
internal sealed record PluginInstall(string Id, string Market, string Folder, JsonElement About, JsonElement Install, string Prefix, string Source, bool Elsewhere, IReadOnlyList<JsonElement> All);

public static class SkillReader
{
    // How many of the newest session logs are searched for the built-in skills, and how much of the beginning of each.
    private const int LogsToSearch = 20, LogPart = 2_000_000;
    private static readonly JsonDocumentOptions Tolerant = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    // Looks at everything once. Takes a fraction of a second, so call it in the background. With a folder, the states are those
    // of a session started there; without one, those that count wherever a folder has no settings of its own. "Others" are
    // folders to compare with. Claude Code only takes the settings of the very folder a session starts in, not of those above
    // it, and puts them together skill by skill: the user's own for the folder first, then the shared ones, then the general.
    public static SkillReport Read(string claudeFolder, string? folder = null, IReadOnlyList<string>? others = null)
    {
        var problems = new List<string>();
        var skills = new List<Skill>();
        using var settings = Json(Path.Combine(claudeFolder, "settings.json"), problems);
        using var own = folder == null ? null : Json(SkillFolders.OwnFile(folder), problems);
        using var shared = folder == null ? null : Json(SkillFolders.SharedFile(folder), problems);
        var overrides = Layers("skillOverrides", own, shared, settings);

        ReadPersonal(claudeFolder, overrides, skills);
        var counts = Compare(others ?? [], overrides[^1], compare: folder == null, skills, problems);
        ReadPlugins(claudeFolder, folder, Layers("enabledPlugins", own, shared, settings), skills, problems);
        ReadSynced(claudeFolder, overrides, skills, problems);
        var from = ReadBuiltIn(claudeFolder, overrides, skills);
        ReadLastUse(claudeFolder, skills, problems);

        // The same skill can be there twice, for example as a personal one and from claude.ai.
        var places = skills.ToLookup(ShortName, StringComparer.OrdinalIgnoreCase);
        var all = skills.Select(s => s with { AlsoIn = string.Join(", ", places[ShortName(s)].Where(o => !ReferenceEquals(o, s)).Select(Place).Distinct()) })
            .OrderBy(s => s.Group).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return new(all, problems, from, counts);
    }

    // One group of settings from the three files, the one that wins first.
    internal static JsonElement[] Layers(string name, JsonDocument? own, JsonDocument? shared, JsonDocument? general) =>
        [Field(own?.RootElement, name), Field(shared?.RootElement, name), Field(general?.RootElement, name)];

    // Counts the settings of its own that each folder has for the skills found so far and, if wanted, notes with each skill
    // which folders treat it differently from the general settings.
    private static Dictionary<string, int> Compare(IReadOnlyList<string> folders, JsonElement general, bool compare, List<Skill> skills, List<string> problems)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (string folder in folders)
        {
            using var own = Json(SkillFolders.OwnFile(folder), problems);
            using var shared = Json(SkillFolders.SharedFile(folder), problems);
            JsonElement mine = Field(own?.RootElement, "skillOverrides"), ours = Field(shared?.RootElement, "skillOverrides");
            counts[folder] = skills.Count(s => Choice([mine], s.Keys) != "");
            for (int i = 0; compare && i < skills.Count; i++)
            {
                var there = StateOf([], [mine, ours, general], skills[i].Keys);
                if (there != skills[i].Setting) skills[i] = skills[i] with { Elsewhere = [.. skills[i].Elsewhere, (folder, there)] };
            }
        }
        return counts;
    }

    // ---------- The groups ----------

    // The user's own skills and older-style commands. Where they came from is what their own header says.
    private static void ReadPersonal(string claudeFolder, JsonElement[] overrides, List<Skill> skills)
    {
        var found = SkillsIn(Path.Combine(claudeFolder, "skills")).Concat(CommandsIn(Path.Combine(claudeFolder, "commands"))).ToList();
        var folders = found.Select(FolderName).ToHashSet(StringComparer.Ordinal);
        foreach (string file in found)
        {
            var (fields, about) = Header(file);
            string folder = FolderName(file), name = Value(fields, "name"), source = SourceOf(about);
            bool isSkill = IsSkillFile(file);
            // Claude Code's settings use the folder's name. An entry under the name in the header counts too, unless that is
            // the folder of another skill.
            string[] keys = name != "" && name != folder && !folders.Contains(name) ? [folder, name] : [folder];
            var group = source == "" ? SkillGroup.Unknown : SkillGroup.Copied;
            string label = !isSkill ? $"{folder} (command)" : name != "" && name != folder ? $"{folder} ({name})" : folder;
            skills.Add(new(group, label, OneLine(Value(fields, "description")), source, StateOf(fields, overrides, keys), file)
            {
                Author = AuthorOf(fields, about),
                Keys = keys, Setting = StateOf([], overrides, keys), IsOwn = Choice([overrides[0]], keys) != "", Inherited = StateOf([], overrides[1..], keys),
            });
        }
    }

    // The skills that came with plugins. Claude Code keeps a list of the installed plugins and their folders.
    private static void ReadPlugins(string claudeFolder, string? here, JsonElement[] enabled, List<Skill> skills, List<string> problems)
    {
        foreach (var plugin in Installed(claudeFolder, here, problems, "skills"))
        {
            var state = plugin.Elsewhere ? SkillState.ProjectOnly : IsEnabled(enabled, plugin.Id, plugin.About) ? SkillState.On : SkillState.PluginOff;
            foreach (string file in PluginFiles(plugin.Folder, plugin.About))
            {
                var (fields, about) = Header(file);
                bool isSkill = IsSkillFile(file);
                string name = isSkill && Value(fields, "name") is { Length: > 0 } given ? given : FolderName(file);
                skills.Add(new(SkillGroup.Plugin, $"{plugin.Prefix}:{name}{(isSkill ? "" : " (command)")}", OneLine(Value(fields, "description")), plugin.Source,
                    state == SkillState.On ? StateOf(fields, [], []) : state, file) { Author = FirstOf(AuthorOf(fields, about), AuthorOf(plugin.About)) });
            }
        }
    }

    // The installed plugins, each once. One can be installed several times, for all projects and for single ones. A session
    // then uses the first in Claude Code's list that has files and is for all projects or for the project the session
    // starts in (tested with Claude Code 2.1.358). If there is none, the first with files is described, as one that belongs
    // to another project. "Wanted" says in a message what can't be listed if the files of one are missing.
    internal static List<PluginInstall> Installed(string claudeFolder, string? here, List<string> problems, string wanted)
    {
        var plugins = new List<PluginInstall>();
        using var installed = Json(Path.Combine(claudeFolder, "plugins", "installed_plugins.json"), problems);
        using var markets = Json(Path.Combine(claudeFolder, "plugins", "known_marketplaces.json"), problems);
        foreach (var plugin in Fields(Field(installed?.RootElement, "plugins")))
        {
            if (plugin.Value.ValueKind != JsonValueKind.Array) continue;
            var all = plugin.Value.EnumerateArray().Select(i => i.Clone()).ToList();
            var present = all.Where(i => i.Text("installPath") is { Length: > 0 } f && Directory.Exists(f)).ToList();
            if (present.Count == 0)
            {
                if (all.Count > 0) problems.Add($"The files of the plugin {plugin.Name} are missing, so its {wanted} are not listed.");
                continue;
            }
            bool Counts(JsonElement i) => i.Text("projectPath") is var project && (project == "" || here != null && SkillFolders.SameProject(project, here));
            int first = present.FindIndex(Counts);
            var install = present[Math.Max(first, 0)];
            string folder = install.Text("installPath");
            using var manifest = Json(Path.Combine(folder, ".claude-plugin", "plugin.json"), problems);
            var about = manifest?.RootElement.Clone() ?? default;
            string[] parts = plugin.Name.Split('@', 2);
            // The name in the plugin's own description is the one you type.
            string prefix = about.Text("name") is { Length: > 0 } own ? own : parts[0], market = parts.Length > 1 ? parts[1] : "";
            string repository = Field(about, "repository") is var r && r.ValueKind == JsonValueKind.Object ? r.Text("url") : about.Text("repository");
            string marketRepository = Field(Field(markets?.RootElement, market), "source").Text("repo");
            string source = FirstOf(repository, about.Text("homepage"), Field(about, "author").Text("url"), marketRepository == "" ? "" : $"https://github.com/{marketRepository}", market);
            plugins.Add(new(plugin.Name, market, folder, about, install, prefix, source, first < 0, all));
        }
        return plugins;
    }

    // Whether a plugin is on: what the settings say, else what the plugin itself says, else yes.
    internal static bool IsEnabled(JsonElement[] enabled, string plugin, JsonElement about) =>
        enabled.Select(e => Field(e, plugin).ValueKind).FirstOrDefault(k => k != JsonValueKind.Undefined) switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => Field(about, "defaultEnabled").ValueKind != JsonValueKind.False,
        };

    // The skill files of a plugin: in its "skills" folder and in others that its description names. A plugin with neither can
    // be a single skill itself. Older-style commands count as well.
    internal static IEnumerable<string> PluginFiles(string folder, JsonElement about)
    {
        var files = SkillsIn(Path.Combine(folder, "skills")).ToList();
        foreach (string name in Texts(Field(about, "skills")))
        {
            string there = Path.GetFullPath(Path.Combine(folder, name));
            if (File.Exists(Path.Combine(there, "SKILL.md"))) files.Add(Path.Combine(there, "SKILL.md"));
            else files.AddRange(SkillsIn(there));
        }
        if (files.Count == 0 && File.Exists(Path.Combine(folder, "SKILL.md"))) files.Add(Path.Combine(folder, "SKILL.md"));
        // The same file can be reached in two ways.
        return files.Concat(PluginCommands(folder, about)).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    // The command files of a plugin. If its description names some, they replace the usual folder. It can name files or folders,
    // or give each command a name with its file as "source".
    private static IEnumerable<string> PluginCommands(string folder, JsonElement about)
    {
        var named = Field(about, "commands");
        if (named.ValueKind == JsonValueKind.Object) return Fields(named).Select(c => c.Value.Text("source")).Where(s => s != "").Select(s => Path.Combine(folder, s)).Where(File.Exists);
        return Texts(named).Select(n => Path.Combine(folder, n)).DefaultIfEmpty(Path.Combine(folder, "commands")).SelectMany(p => File.Exists(p) ? [p] : CommandsIn(p));
    }

    // The skills that Claude Code downloaded from the user's claude.ai account. A list in each folder names them.
    private static void ReadSynced(string claudeFolder, JsonElement[] overrides, List<Skill> skills, List<string> problems)
    {
        var seen = new HashSet<string>();
        foreach (string folder in Folders(Path.Combine(claudeFolder, "skills", "synced")))
        {
            using var list = Json(Path.Combine(folder, "manifest.json"), problems);
            var items = Field(list?.RootElement, "skills");
            if (items.ValueKind != JsonValueKind.Array) continue;
            foreach (var item in items.EnumerateArray())
            {
                string name = item.Text("name"), maker = item.Text("source"), full = $"anthropic-skills:{name}";
                if (name == "" || !seen.Add(full)) continue;
                string file = Path.Combine(folder, name, "SKILL.md");
                bool there = File.Exists(file);
                var (fields, about) = there ? Header(file) : ([], []);
                skills.Add(new(SkillGroup.Synced, full, OneLine(item.Text("description")), maker.StartsWith("anthropic", StringComparison.OrdinalIgnoreCase) ? "Anthropic" : maker,
                    StateOf(fields, overrides, [full]), there ? file : null) { Author = AuthorOf(fields, about) });
            }
        }
    }

    // The skills inside Claude Code have no folder. But at the start of a session it notes in the log which skills Claude can
    // use, so the names there that belong to no other group are the built-in ones. The newest session is taken, because an
    // older log also names skills that were deleted since. Returns when that session began.
    private static DateTime? ReadBuiltIn(string claudeFolder, JsonElement[] overrides, List<Skill> skills)
    {
        var known = skills.Where(s => s.Group < SkillGroup.Plugin).SelectMany(s => s.Keys).ToHashSet(StringComparer.Ordinal);
        foreach (string log in NewestLogs(claudeFolder))
        {
            DateTime? from = null;
            var names = new HashSet<string>();
            foreach (string line in LinesWith(log, "\"skill_listing\""))
            {
                try
                {
                    using var entry = JsonDocument.Parse(line);
                    var listing = Field(entry.RootElement, "attachment");
                    if (listing.Text("type") != "skill_listing" || (from == null && !listing.Flag("isInitial"))) continue;
                    from ??= Field(entry.RootElement, "timestamp") is var t && t.ValueKind == JsonValueKind.String && t.TryGetDateTime(out var time) ? time.ToLocalTime() : File.GetCreationTime(log);
                    string folder = entry.RootElement.Text("cwd");
                    foreach (var (name, description) in Listed(listing))
                    {
                        // With a colon it belongs to a plugin or to claude.ai. A project's own skills are not shown at all.
                        if (name.Contains(':') || known.Contains(name) || !names.Add(name) || IsProjectSkill(folder, name)) continue;
                        skills.Add(new(SkillGroup.BuiltIn, name, OneLine(description), "Claude Code", StateOf([], overrides, [name]), null));
                    }
                }
                catch (JsonException) { }
            }
            if (from != null) return from;
        }
        return null;
    }

    // Notes with each skill when it was last used. Claude Code keeps that itself, under "skillUsage" in the file ".claude.json",
    // with the name a skill is started by and the time in milliseconds since 1970, whether Claude or the user started it. That
    // file also holds private things, such as the account; nothing else in it is looked at.
    private static void ReadLastUse(string claudeFolder, List<Skill> skills, List<string> problems)
    {
        using var state = Json(StateFile(claudeFolder), problems);
        var usage = Field(state?.RootElement, "skillUsage");
        if (usage.ValueKind != JsonValueKind.Object) return;
        for (int i = 0; i < skills.Count; i++)
        {
            // A skill of the user can be recorded under the name of its folder or the one in its header.
            IEnumerable<string> names = skills[i].Keys.Count > 0 ? skills[i].Keys : [skills[i].Name.Replace(" (command)", "")];
            long last = names.Max(name => Field(usage, name).Number("lastUsedAt"));
            // A number that is no possible time counts as no record.
            bool isTime = last > 0 && last <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds();
            skills[i] = skills[i] with { UseKnown = true, LastUsed = isTime ? DateTimeOffset.FromUnixTimeMilliseconds(last).LocalDateTime : null };
        }
    }

    // The file ".claude.json", in which Claude Code notes what it has to remember. It is beside the usual folder ".claude", but
    // inside a folder chosen with CLAUDE_CONFIG_DIR.
    internal static string StateFile(string claudeFolder)
    {
        string file = Path.Combine(claudeFolder, ".claude.json");
        return !File.Exists(file) && Path.GetFileName(claudeFolder) == ".claude" ? claudeFolder + ".json" : file;
    }

    // After so many days the exact time no longer matters (decided by the user).
    public const int LongUnused = 30;

    // How many calendar days ago a skill was last used. One without any recorded use counts as unused since the record began, or
    // else for longer than anyone can tell. Nothing if there is no record at all.
    public static int? DaysUnused(Skill skill, DateTime now) =>
        // The clock can have been set back since, so a time in the future counts as today.
        !skill.UseKnown ? null : (skill.LastUsed ?? skill.KnownSince) is { } last ? Math.Max(0, (now.Date - last.Date).Days) : int.MaxValue;

    // Says the same in a few words. Empty if nothing is known.
    public static string LastUse(Skill skill, DateTime now) => DaysUnused(skill, now) switch
    {
        <= LongUnused when skill is { LastUsed: null, KnownSince: { } since } => $"No use recorded since {since.ToString("d MMMM", System.Globalization.CultureInfo.GetCultureInfo("en-GB"))}",
        null => "", 0 => "Used today", 1 => "Used yesterday", <= LongUnused and var days => $"Used {days} days ago", _ => $"Unused >{LongUnused} days",
    };

    // Splits a list of skills in a log into names and descriptions. The text has the form "- name: description", in the order
    // of the names, and a description can have several lines or be missing.
    private static IEnumerable<(string Name, string Description)> Listed(JsonElement listing)
    {
        var field = Field(listing, "names");
        if (field.ValueKind != JsonValueKind.Array) yield break;
        var names = field.EnumerateArray().Select(n => n.TextValue()).Where(n => n != "").ToList();
        string text = "\n" + listing.Text("content") + "\n";
        int at = 0;
        for (int i = 0; i < names.Count; i++)
        {
            int start = Start(names[i], at);
            if (start < 0) { yield return (names[i], ""); continue; }
            int from = start + names[i].Length + 3;
            int end = i + 1 < names.Count ? Start(names[i + 1], from) : -1;
            yield return (names[i], text[from..(end < 0 ? text.Length : end)].TrimStart(':').Trim());
            at = from;
        }

        // Where the entry of a name begins: at the start of a line, and followed by a colon or the end of the line.
        int Start(string name, int after)
        {
            int colon = text.IndexOf($"\n- {name}:", after, StringComparison.Ordinal), alone = text.IndexOf($"\n- {name}\n", after, StringComparison.Ordinal);
            return colon < 0 ? alone : alone < 0 ? colon : Math.Min(colon, alone);
        }
    }

    // Whether a folder, or one above it, has a project skill or command of this name.
    private static bool IsProjectSkill(string folder, string name)
    {
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        for (string? at = folder; !string.IsNullOrEmpty(at); at = Path.GetDirectoryName(at))
            if (File.Exists(Path.Combine(at, ".claude", "skills", name, "SKILL.md")) || File.Exists(Path.Combine(at, ".claude", "commands", name + ".md"))) return true;
        return false;
    }

    // ---------- Whether a skill is on ----------

    // What the settings say about a skill, or an empty text. The first of the settings that names it counts.
    private static string Choice(JsonElement[] overrides, IReadOnlyList<string> keys) =>
        overrides.SelectMany(o => keys.Select(k => o.Text(k))).FirstOrDefault(c => c != "") ?? "";

    // The settings decide first, then what the skill's own header says.
    private static SkillState StateOf(Dictionary<string, string> fields, JsonElement[] overrides, IReadOnlyList<string> keys)
    {
        string choice = Choice(overrides, keys);
        if (choice == "off") return SkillState.Off;
        if (choice == "user-invocable-only" || IsYes(Value(fields, "disable-model-invocation"))) return SkillState.TypedOnly;
        if (IsNo(Value(fields, "user-invocable"))) return SkillState.ClaudeOnly;
        return choice == "name-only" ? SkillState.NameOnly : SkillState.On;
    }

    // Claude Code accepts these words for yes and no in a header.
    private static bool IsYes(string value) => value.ToLowerInvariant() is "true" or "yes" or "on" or "1";
    private static bool IsNo(string value) => value.ToLowerInvariant() is "false" or "no" or "off" or "0";

    // ---------- The header of a skill file ----------

    // Reads the lines between the two "---" at the top. Returns the fields, and separately those inside "metadata". This reads
    // only the simple forms that skills use, so that no extra package is needed.
    public static (Dictionary<string, string> Fields, Dictionary<string, string> About) Header(string file)
    {
        var fields = new Dictionary<string, string>();
        var about = new Dictionary<string, string>();
        string text;
        try { text = ReadOnlyFile.ReadText(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (fields, about); }
        var head = Regex.Match(text, @"^---[ \t]*\r?\n(.*?)\r?\n---", RegexOptions.Singleline);
        if (!head.Success) return (fields, about);

        string section = "", key = "";
        int indent = 0;
        foreach (string line in head.Groups[1].Value.Split('\n').Select(l => l.TrimEnd()).Where(l => l != ""))
        {
            int depth = line.Length - line.TrimStart().Length;
            var pair = Regex.Match(line, @"^\s*([\w-]+):(?:\s+(.*))?$");
            // In the header of an agent, the tools can stand below each other, each behind a "-".
            var item = Regex.Match(line, @"^\s*-\s+(.*)$");
            if (item.Success && section is "tools" or "disallowedTools" && !pair.Success)
            {
                fields[section] = string.Join(", ", new[] { Value(fields, section), Clean(item.Groups[1].Value) }.Where(v => v != ""));
                continue;
            }
            // A line at the left edge starts a new field.
            if (depth == 0)
            {
                (section, key, indent) = (pair.Groups[1].Value, "", 0);
                if (pair.Success) fields[section] = Clean(pair.Groups[2].Value);
            }
            // The first line under "metadata" sets how far its fields are indented; what stands deeper is text.
            else if (section == "metadata" && pair.Success && (indent == 0 || depth <= indent))
            {
                (indent, key) = (depth, pair.Groups[1].Value);
                about[key] = Clean(pair.Groups[2].Value);
            }
            // Any other indented line goes on with the value above it.
            else
            {
                var (target, name) = section == "metadata" ? (about, key) : (fields, section);
                if (name != "") target[name] = Clean($"{Value(target, name)} {line.Trim()}");
            }
        }
        return (fields, about);
    }

    // Takes a value out of its quotation marks, or removes a remark behind it. ">" and "|" only say that the text follows on
    // the next lines.
    private static string Clean(string value)
    {
        value = value.Trim();
        if (Regex.IsMatch(value, @"^[>|][+-]?\d*$")) return "";
        var quoted = Regex.Match(value, @"^([""'])(.*)\1\s*(?:#.*)?$");
        if (quoted.Success) return quoted.Groups[1].Value == "'" ? quoted.Groups[2].Value.Replace("''", "'") : quoted.Groups[2].Value.Replace("\\\"", "\"");
        return Regex.Replace(value, @"(^|\s+)#.*$", "");
    }

    // ---------- Small helpers ----------

    // Whether a file is that of a skill, not of a command.
    internal static bool IsSkillFile(string file) => Path.GetFileName(file).Equals("SKILL.md", StringComparison.OrdinalIgnoreCase);
    // A skill is named after its folder, a command after its file.
    internal static string FolderName(string file) => IsSkillFile(file) ? Path.GetFileName(Path.GetDirectoryName(file)!) : Path.GetFileNameWithoutExtension(file);
    // The name without the plugin in front of it, to find skills that are there twice.
    private static string ShortName(Skill s) => s.Keys.Count > 0 ? s.Keys[0] : s.Name.Replace(" (command)", "").Split(':')[^1];
    // A text in one line, with single spaces.
    internal static string OneLine(string text) => Regex.Replace(text, @"\s+", " ").Trim();
    // A field of a header, or an empty text.
    internal static string Value(Dictionary<string, string> fields, string name) => fields.GetValueOrDefault(name, "");
    // Where a skill or agent was copied from. "original" says only that it is no copy, not who made it, so it counts as no source.
    internal static string SourceOf(Dictionary<string, string> about) => Value(about, "source") is var source && source.Equals("original", StringComparison.OrdinalIgnoreCase) ? "" : source;
    // Who made a skill or agent, from its header: usually inside "metadata".
    internal static string AuthorOf(Dictionary<string, string> fields, Dictionary<string, string> about) => FirstOf(Value(about, "author"), Value(fields, "author"));
    // Who made a plugin or server, from its description: a text, or a name with an address. A server has no official place for it,
    // but Claude Code keeps an author that somebody wrote there (tested with 2.1.358).
    internal static string AuthorOf(JsonElement about) =>
        new[] { Field(about, "author"), Field(Field(about, "metadata"), "author") }.Select(a => a.ValueKind == JsonValueKind.Object ? a.Text("name") : a.TextValue()).FirstOrDefault(a => a != "") ?? "";
    // Whether an author is the person of this name. An address behind the name, as in "Ann <ann@example.com>", does not matter.
    internal static bool IsSame(string author, string me) => me.Trim() != "" && Regex.Replace(author, @"\s*[<(].*$", "").Trim().Equals(me.Trim(), StringComparison.OrdinalIgnoreCase);
    // The first of these texts that is not empty.
    internal static string FirstOf(params string[] texts) => texts.FirstOrDefault(t => t != "") ?? "";

    // Names a place where a skill is, for the remark on skills that are there twice.
    private static string Place(Skill s) => s.Group switch
    {
        SkillGroup.Plugin => $"plugin {s.Name.Split(':')[0]}{(s.State == SkillState.PluginOff ? " (off)" : "")}",
        SkillGroup.Synced => "claude.ai",
        SkillGroup.BuiltIn => "Claude Code",
        _ => "your own skills",
    };

    // The skills in a folder: one folder each, with a file SKILL.md in it.
    private static IEnumerable<string> SkillsIn(string folder) =>
        Folders(folder).Select(f => Path.Combine(f, "SKILL.md")).Where(File.Exists);

    // All text files (.md) in a folder and the folders in it: commands, or agents. None if the folder can't be read.
    internal static IEnumerable<string> CommandsIn(string folder)
    {
        try { return Directory.Exists(folder) ? Directory.GetFiles(folder, "*.md", SearchOption.AllDirectories) : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    // The folders in a folder. None if it can't be read.
    private static string[] Folders(string folder)
    {
        try { return Directory.Exists(folder) ? Directory.GetDirectories(folder) : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    // The logs of the sessions that began last.
    internal static IEnumerable<string> NewestLogs(string claudeFolder)
    {
        try
        {
            return Folders(Path.Combine(claudeFolder, "projects")).SelectMany(p => new DirectoryInfo(p).GetFiles("*.jsonl"))
                .OrderByDescending(f => f.CreationTimeUtc).Take(LogsToSearch).Select(f => f.FullName).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    // The whole lines with one of these words in the first part of a log. The rest of it, which can be very large, is not read. The word is
    // looked for before a line becomes text, and in small pieces: turning whole parts into text used about 10 MB for each log,
    // which .NET kept long afterwards, because this app does too little to make it clean up.
    internal static List<string> LinesWith(string log, params string[] words)
    {
        var found = new List<string>();
        byte[][] sought = [.. words.Select(Encoding.UTF8.GetBytes)];
        try
        {
            using var file = ReadOnlyFile.Open(log);
            // A line can be longer than the piece of memory. Then that grows until the line fits.
            byte[] piece = new byte[64 * 1024];
            int held = 0;
            for (int read = 0, got; (got = file.Read(piece, held, Math.Min(piece.Length - held, LogPart - read))) > 0; read += got)
            {
                held += got;
                int start = 0;
                while (Array.IndexOf(piece, (byte)'\n', start, held - start) is var end && end >= 0)
                {
                    var line = piece.AsSpan(start, end - start);
                    foreach (byte[] word in sought)
                        if (line.IndexOf(word) >= 0) { found.Add(Encoding.UTF8.GetString(line)); break; }
                    start = end + 1;
                }
                // Move the unfinished line to the front.
                held -= start;
                Buffer.BlockCopy(piece, start, piece, 0, held);
                if (held == piece.Length) Array.Resize(ref piece, piece.Length * 2);
            }
            return found;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    // Opens one of Claude Code's lists. A missing one counts as empty; one that can't be read is also reported.
    internal static JsonDocument? Json(string file, List<string> problems)
    {
        try { return File.Exists(file) ? JsonDocument.Parse(ReadOnlyFile.ReadText(file), Tolerant) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            problems.Add($"{file} could not be read, so something may be missing here or shown with the wrong state. Try Refresh.");
            return null;
        }
    }

    // A field of a group of fields, or an undefined value.
    internal static JsonElement Field(JsonElement? of, string name) =>
        of is { ValueKind: JsonValueKind.Object } group && group.TryGetProperty(name, out var value) ? value : default;
    // A text, or all texts of a list, without empty ones.
    internal static List<string> Texts(JsonElement of) =>
        (of.ValueKind == JsonValueKind.Array ? of.EnumerateArray().Select(e => e.TextValue()) : [of.TextValue()]).Where(t => t != "").ToList();
    // All fields of a group of fields; none if it is something else.
    internal static IEnumerable<JsonProperty> Fields(JsonElement of) => of.ValueKind == JsonValueKind.Object ? of.EnumerateObject() : [];
}
