// Switches skills, agents, plugins and MCP servers in Claude Code's settings, either the general ones or the user's own for one
// folder: a skill by its entry under "skillOverrides", a plugin by its entry under "enabledPlugins", an agent by a rule such as
// "Agent(Explore)" under "permissions" > "deny", and a server by its name under "deniedMcpServers". This is the only place where the
// app writes to a file of Claude Code, and only when the user clicks (setting "Switch extensions on and off"). The files of the
// skills, agents and plugins, and what a server is set up with, are never changed.
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VitalSignsStrip.Core;

public static class SkillSwitch
{
    private static readonly Lock OneAtATime = new();

    // WARNING: changes Claude Code's settings.json, or the settings.local.json of a folder. "Change" gets the text and returns the
    // new one. To lose nothing in it: only the one entry is changed and the rest of the text stays as it is; a busy or damaged file is left alone; a copy is kept at "copyTo" first; the new text takes the
    // old one's place in one step; and just before that, the file must still be the one that was read. Claude Code could
    // only be overwritten if it saved in the very instant between that look and the exchange.
    // Fails with an IOException, UnauthorizedAccessException or JsonException; then nothing was changed.
    public static void Set(string settingsFile, string copyTo, Func<string, string> change)
    {
        lock (OneAtATime)
        {
            // Some people keep the real file elsewhere, with only a link here. The link must stay a link.
            string file = File.Exists(settingsFile) ? File.ResolveLinkTarget(settingsFile, returnFinalTarget: true)?.FullName ?? settingsFile : settingsFile;
            // If Claude Code saves at the same moment, start again from what it saved.
            for (int attempt = 1; ; attempt++)
            {
                byte[]? before = Bytes(file);
                string text = before == null ? "{}" : Encoding.UTF8.GetString(before);
                string changed = change(text);
                if (changed == text) return;
                if (before != null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(copyTo)!);
                    File.WriteAllBytes(copyTo, before);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                string next = file + ".new-by-session-monitor";
                try
                {
                    using (var writer = new FileStream(next, FileMode.Create))
                    {
                        writer.Write(Encoding.UTF8.GetBytes(changed));
                        writer.Flush(flushToDisk: true);
                    }
                    if (Same(before, Bytes(file)))
                    {
                        File.Move(next, file, overwrite: true);
                        return;
                    }
                }
                finally { File.Delete(next); }
                if (attempt == 3) throw new IOException("The file keeps changing.");
            }
        }
    }

    // The text of the settings with the skill's entry set. No state removes the entry, so that the general setting counts
    // again. In the general settings, "on" needs no entry; in a folder it does, or "off" in the general ones would win.
    // Everything else, also the layout and remarks, stays. Fails with a JsonException if the text is damaged.
    public static string Change(string text, IReadOnlyList<string> keys, SkillState? state, bool inFolder = false)
    {
        string? value = state switch
        {
            null => null,
            SkillState.On => inFolder ? "on" : null,
            SkillState.NameOnly => "name-only",
            SkillState.TypedOnly => "user-invocable-only",
            SkillState.Off => "off",
            _ => throw new ArgumentOutOfRangeException(nameof(state)),
        };
        return Put(text, "skillOverrides", keys, value);
    }

    // The same for a plugin. Both on and off are written, because a plugin can be off by itself.
    public static string ChangePlugin(string text, string id, bool? on) => Put(text, "enabledPlugins", [id], on is { } value ? JsonValue.Create(value) : null);

    // The same for an agent: adds the rule that blocks it, or removes every rule that blocks this one agent. All other rules
    // stay as they are. "Task" is the older word for "Agent".
    public static string ChangeAgent(string text, string name, bool blocked)
    {
        if (!AgentReader.CanBlock(name)) throw new JsonException($"\"{name}\" can't be used in a rule.");
        var expected = Parse(text);
        if (expected.ContainsKey("permissions") && expected["permissions"] is not JsonObject) throw new JsonException("\"permissions\" has an unexpected form.");
        var permissions = expected["permissions"] as JsonObject;
        if (permissions?.ContainsKey("deny") == true && permissions["deny"] is not JsonArray) throw new JsonException("\"deny\" has an unexpected form.");
        var rules = permissions?["deny"] as JsonArray;
        bool IsRule(string? rule) => rule != null && AgentReader.RuleName(rule) == name;
        var there = (rules ?? []).Where(r => r is JsonValue v && v.TryGetValue(out string? rule) && IsRule(rule)).ToList();
        if (blocked == there.Count > 0) return text;

        string changed = text, newLine = NewLine(text), added = JsonSerializer.Serialize($"Agent({name})", Plain);
        if (blocked)
        {
            var top = Entries(text, 0, out int start);
            string list = $"\"deny\": [{newLine}      {added}{newLine}    ]";
            if (Find(top, "permissions") is not { } section) changed = Insert(text, top, start, $"\"permissions\": {{{newLine}    {list}{newLine}  }}", "  ", "", newLine);
            else
            {
                var inside = Entries(text, section.ValueStart, out start);
                if (Find(inside, "deny") is not { } deny) changed = Insert(text, inside, start, list, "    ", "  ", newLine);
                else changed = Insert(text, Entries(text, deny.ValueStart, out start), start, added, "      ", "    ", newLine);
            }
            if (permissions == null) expected["permissions"] = permissions = [];
            if (rules == null) permissions["deny"] = rules = [];
            rules.Add($"Agent({name})");
        }
        else
        {
            foreach (var rule in there) rules!.Remove(rule);
            while (Find(Entries(changed, Find(Entries(changed, 0, out _), "permissions")!.Value.ValueStart, out _), "deny") is { } deny)
            {
                var items = Entries(changed, deny.ValueStart, out int start);
                int i = items.FindLastIndex(e => IsRule(e.Name));
                if (i < 0) break;
                changed = Cut(changed, items, i, start, deny.End);
            }
        }
        return Checked(expected, changed);
    }

    // The same for an MCP server: adds an entry with its name to the list of blocked servers, or removes every entry that blocks it
    // by its name alone. Entries about a command or an address stay as they are.
    public static string ChangeServer(string text, string name, bool blocked)
    {
        if (!McpReader.CanBlock(name)) throw new JsonException($"\"{name}\" can't be used in the list of blocked servers.");
        const string group = "deniedMcpServers";
        static bool Names(JsonNode? rule, string name) => rule is JsonObject one && one["serverName"] is JsonValue v && v.TryGetValue(out string? given) && given == name;
        var expected = Parse(text);
        if (expected.ContainsKey(group) && expected[group] is not JsonArray) throw new JsonException($"\"{group}\" has an unexpected form.");
        var rules = expected[group] as JsonArray;
        var there = (rules ?? []).Where(r => Names(r, name)).ToList();
        if (blocked == there.Count > 0) return text;

        string changed = text, newLine = NewLine(text), added = $"{{ \"serverName\": {JsonSerializer.Serialize(name, Plain)} }}";
        if (blocked)
        {
            var top = Entries(text, 0, out int start);
            changed = Find(top, group) is { } list ? Insert(text, Entries(text, list.ValueStart, out start), start, added, "    ", "  ", newLine)
                : Insert(text, top, start, $"\"{group}\": [{newLine}    {added}{newLine}  ]", "  ", "", newLine);
            if (rules == null) expected[group] = rules = [];
            rules.Add(new JsonObject { ["serverName"] = name });
        }
        else
        {
            foreach (var rule in there) rules!.Remove(rule);
            while (Find(Entries(changed, 0, out _), group) is { } list)
            {
                var items = Entries(changed, list.ValueStart, out int start);
                int i = items.FindLastIndex(e => changed[e.ValueStart] == '{' && Names(Parse(changed[e.ValueStart..e.End]), name));
                if (i < 0) break;
                changed = Cut(changed, items, i, start, list.End);
            }
        }
        return Checked(expected, changed);
    }

    // The text with one entry of a group of settings set, or without it if there is no value.
    private static string Put(string text, string group, IReadOnlyList<string> keys, JsonNode? value)
    {
        var expected = Parse(text);
        if (expected.ContainsKey(group) && expected[group] is not JsonObject) throw new JsonException($"\"{group}\" has an unexpected form.");

        string changed = text;
        // Entries under the skill's other name would still count, so they go. The first name is the one that is written.
        foreach (string key in value == null ? keys : keys.Skip(1)) changed = Without(changed, group, key);
        if (value != null) changed = With(changed, group, keys[0], value.ToJsonString());

        var section = expected[group] as JsonObject;
        foreach (string key in keys) section?.Remove(key);
        if (value != null)
        {
            if (section == null) expected[group] = section = [];
            section[keys[0]] = value;
        }
        return Checked(expected, changed);
    }

    // Compares the new text with what it has to say, before anything is saved.
    private static string Checked(JsonObject expected, string changed) =>
        JsonNode.DeepEquals(expected, Parse(changed)) ? changed : throw new JsonException("The change could not be made safely.");

    // ---------- Changing the text ----------

    // Where an entry stands in the text: from the start of its name to the end of its value.
    private readonly record struct Entry(string Name, int Start, int ValueStart, int End);

    // Letters such as "é" are written as they are, not as numbers.
    private static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    // How the file ends its lines, so that a new line fits in.
    private static string NewLine(string text) => text.Contains("\r\n") ? "\r\n" : "\n";

    // Sets one entry of a group to these words. An entry that is there gets the new value in its place; otherwise the entry, and if
    // needed the whole group, is added at the end.
    private static string With(string text, string group, string key, string words)
    {
        string newLine = NewLine(text), name = JsonSerializer.Serialize(key, Plain);
        var top = Entries(text, 0, out int topStart);
        if (Find(top, group) is not { } section)
            return Insert(text, top, topStart, $"\"{group}\": {{{newLine}    {name}: {words}{newLine}  }}", "  ", "", newLine);
        var inside = Entries(text, section.ValueStart, out int start);
        if (Find(inside, key) is { } old) return text[..old.ValueStart] + words + text[old.End..];
        return Insert(text, inside, start, $"{name}: {words}", "    ", "  ", newLine);
    }

    // Adds an entry behind the last one, indented like it.
    private static string Insert(string text, List<Entry> entries, int start, string entry, string indent, string closing, string newLine)
    {
        if (entries.Count == 0) return text[..(start + 1)] + newLine + indent + entry + (NextIsBreak(text, start + 1) ? "" : newLine + closing) + text[(start + 1)..];
        var last = entries[^1];
        int lineStart = text.LastIndexOf('\n', last.Start) + 1;
        string before = text[lineStart..last.Start];
        // If the whole object stands in one line, the new entry goes there, too.
        string gap = string.IsNullOrWhiteSpace(before) ? newLine + before : " ";
        return text[..last.End] + "," + gap + entry + text[last.End..];
    }

    // Whether a line ends at this place.
    private static bool NextIsBreak(string text, int at) => at < text.Length && text[at] is '\r' or '\n';

    // Removes an entry together with one comma. If the same name is there twice, both go.
    private static string Without(string text, string group, string key)
    {
        while (Find(Entries(text, 0, out _), group) is { } section)
        {
            var inside = Entries(text, section.ValueStart, out int start);
            int i = inside.FindLastIndex(e => e.Name == key);
            if (i < 0) return text;
            text = Cut(text, inside, i, start, section.End);
        }
        return text;
    }

    // Removes one entry of a group or list that goes from "start" to "end".
    private static string Cut(string text, List<Entry> entries, int i, int start, int end) =>
        i + 1 < entries.Count ? text[..entries[i].Start] + text[entries[i + 1].Start..]
        : i > 0 ? text[..entries[i - 1].End] + text[entries[i].End..]
        : text[..(start + 1)] + text[(end - 1)..];

    // The entry with this name, or nothing. If it is there twice, the last one, which is the one that counts.
    private static Entry? Find(List<Entry> entries, string name) =>
        entries.FindLastIndex(e => e.Name == name) is >= 0 and var i ? entries[i] : null;

    // The entries of the group or list that begins at or after "from", with their places in the text, and where its bracket is.
    // In a list, the name of an entry is its text.
    private static List<Entry> Entries(string text, int from, out int start)
    {
        // The reader counts in bytes, and letters such as "é" have more than one, so its places are translated back.
        byte[] bytes = Encoding.UTF8.GetBytes(text[from..]);
        int at = 0, letters = from;
        int Place(long position)
        {
            letters += Encoding.UTF8.GetCharCount(bytes, at, (int)position - at);
            at = (int)position;
            return letters;
        }
        // A mark that some editors put at the start of a file is not part of the settings.
        int mark = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
        var reader = new Utf8JsonReader(bytes.AsSpan(mark), new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, AllowMultipleValues = from > 0 });
        var entries = new List<Entry>();
        reader.Read();
        start = Place(mark + reader.TokenStartIndex);
        bool list = reader.TokenType == JsonTokenType.StartArray;
        while (reader.Read() && reader.TokenType is not (JsonTokenType.EndObject or JsonTokenType.EndArray))
        {
            string name = reader.TokenType is JsonTokenType.PropertyName or JsonTokenType.String ? reader.GetString()! : "";
            int nameStart = Place(mark + reader.TokenStartIndex), valueStart = nameStart;
            if (!list)
            {
                reader.Read();
                valueStart = Place(mark + reader.TokenStartIndex);
            }
            reader.Skip();
            entries.Add(new(name, nameStart, valueStart, Place(mark + reader.BytesConsumed)));
        }
        return entries;
    }

    // Reads the text as a group of fields. If a name is there twice, the last one counts, as it does for Claude Code.
    private static JsonObject Parse(string text)
    {
        using var document = JsonDocument.Parse(text.TrimStart('\uFEFF'), new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        return Node(document.RootElement) as JsonObject ?? throw new JsonException("The file holds no settings.");

        static JsonNode? Node(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Array) return new JsonArray([.. e.EnumerateArray().Select(Node)]);
            if (e.ValueKind != JsonValueKind.Object) return e.ValueKind == JsonValueKind.Null ? null : JsonNode.Parse(e.GetRawText());
            var group = new JsonObject();
            foreach (var field in e.EnumerateObject()) group[field.Name] = Node(field.Value);
            return group;
        }
    }

    // ---------- The file ----------

    // The content of the file, or nothing if there is none. It is opened without locking Claude Code out.
    private static byte[]? Bytes(string file)
    {
        try
        {
            using var stream = ReadOnlyFile.Open(file);
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    // Whether two contents of a file are the same. "Nothing" stands for a file that does not exist.
    private static bool Same(byte[]? a, byte[]? b) => a == null ? b == null : b != null && a.AsSpan().SequenceEqual(b);
}
