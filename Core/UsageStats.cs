// Adds up how many tokens Claude used in the last 30 days, from Claude Code's logs: in total, by model, by session and
// by day. Logs can be gigabytes together, so each file is read once, and after that only what was added to it. What was
// read is kept in memory only.
using System.IO;
using System.Text.Json;

namespace ClaudeSessionMonitor.Core;

// The four kinds of tokens Claude Code notes for each of Claude's messages.
public readonly record struct Tokens(long Input, long Output, long CacheWrite, long CacheRead)
{
    public long Total => Input + Output + CacheWrite + CacheRead;

    public static Tokens operator +(Tokens a, Tokens b) =>
        new(a.Input + b.Input, a.Output + b.Output, a.CacheWrite + b.CacheWrite, a.CacheRead + b.CacheRead);

    // The larger of each kind. One message is noted on several lines, and an earlier line can hold a smaller number.
    public static Tokens Largest(Tokens a, Tokens b) =>
        new(Math.Max(a.Input, b.Input), Math.Max(a.Output, b.Output), Math.Max(a.CacheWrite, b.CacheWrite), Math.Max(a.CacheRead, b.CacheRead));
}

public sealed record ModelUse(string Model, Tokens Tokens);
// "WorkedIn" names the project folders whose files the session worked on most, at most three.
public sealed record SessionUse(string Id, string Title, string Folder, Tokens Tokens, IReadOnlyList<string> WorkedIn);
public sealed record DayUse(DateOnly Day, Tokens Tokens);

// The result: models and sessions with the biggest first, and every one of the 30 days, also those without any use.
// "Cost" holds the same in millionths of a dollar in place of tokens, and "Unpriced" the models whose use it leaves out
// because their price is not known.
public sealed record Statistics(Tokens Total, IReadOnlyList<ModelUse> Models, IReadOnlyList<SessionUse> Sessions, IReadOnlyList<DayUse> Days,
    Statistics? Cost = null, IReadOnlyList<string>? Unpriced = null);

public sealed class UsageStats(string claudeFolder)
{
    public const int DaysShown = 30;
    private const string TemporaryFolders = "Temporary and app folders";

    // "Write1h" is the part of the cache writes that is kept for an hour, which has its own price.
    private readonly record struct Message(DateOnly Day, string Model, Tokens Tokens, long Write1h);

    // What has been read from one log so far.
    private sealed class Log
    {
        public long Offset;    // everything before this position has been read
        public long Length = -1;
        public string Session = "", Folder = "", GivenTitle = "", MadeUpTitle = "";
        public readonly Dictionary<string, Message> Messages = [];
        // How often a file in each project folder was opened or changed.
        public readonly Dictionary<string, int> Worked = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly Dictionary<string, Log> _logs = new(StringComparer.OrdinalIgnoreCase);
    // Each model's name is kept only once, not once per message.
    private readonly Dictionary<string, string> _models = [];

    // The project folder that a folder belongs to: the drive and the first two folders, such as
    // "D:\GITHUB\MyApp". Folders under AppData are made by programs for a short time, so they are one group.
    public static string ProjectOf(string folder)
    {
        if (folder == "") return "Unknown folder";
        var parts = folder.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Contains("AppData", StringComparer.OrdinalIgnoreCase)) return TemporaryFolders;
        // A drive alone keeps its backslash.
        return parts.Length == 1 ? parts[0] + "\\" : string.Join('\\', parts.Take(3));
    }

    // Reads what is new in the logs and adds everything up. "today" is the last of the days shown.
    // Takes seconds the first time, so it must not run on the window's thread, and only one call may run at a time.
    public Statistics Read(DateOnly today, IReadOnlyDictionary<string, ModelPrice>? prices = null, CancellationToken stop = default)
    {
        var first = today.AddDays(1 - DaysShown);
        // A log not written since before the first day can't hold anything from the days shown. A day is added to spare,
        // for time zones.
        var since = first.AddDays(-1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Local).ToUniversalTime();

        var projects = new DirectoryInfo(Path.Combine(claudeFolder, "projects"));
        var found = new List<(FileInfo File, string Session)>();
        if (projects.Exists)
        {
            var everywhere = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            foreach (var file in projects.EnumerateFiles("*.jsonl", everywhere))
            {
                if (file.LastWriteTimeUtc < since) continue;
                // A session's log is "<project>\<session>.jsonl"; those of its subagents are in "<project>\<session>\…".
                string[] parts = Path.GetRelativePath(projects.FullName, file.FullName).Split(Path.DirectorySeparatorChar);
                if (parts.Length < 2) continue;
                found.Add((file, parts.Length == 2 ? Path.GetFileNameWithoutExtension(parts[1]) : parts[1]));
            }
        }

        // Forget logs that are gone or have moved, for example because Claude Code deleted old ones.
        var present = found.Select(f => f.File.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string gone in _logs.Keys.Where(path => !present.Contains(path)).ToList()) _logs.Remove(gone);

        // Oldest first: a session that was continued as a new one repeats earlier messages, which count for the original.
        var ordered = found.OrderBy(f => f.File.CreationTimeUtc).ToList();
        foreach (var (file, session) in ordered)
        {
            stop.ThrowIfCancellationRequested();
            if (!_logs.TryGetValue(file.FullName, out var log)) _logs[file.FullName] = log = new() { Session = session };
            // A file that is busy or gone by now is tried again next time.
            try { Update(file, log, stop); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return Sum(ordered.Select(f => _logs[f.File.FullName]), first, today, prices);
    }

    // Adds up the messages of the days shown. A message counts once, however many logs and lines repeat it.
    private static Statistics Sum(IEnumerable<Log> logs, DateOnly first, DateOnly today, IReadOnlyDictionary<string, ModelPrice>? prices)
    {
        var messages = new Dictionary<string, (Message Message, string Session)>();
        var about = new Dictionary<string, (string Given, string MadeUp, string Folder)>();
        var worked = new Dictionary<string, Dictionary<string, int>>();
        foreach (var log in logs)
        {
            var (given, madeUp, folder) = about.GetValueOrDefault(log.Session, ("", "", ""));
            about[log.Session] = (log.GivenTitle != "" ? log.GivenTitle : given, log.MadeUpTitle != "" ? log.MadeUpTitle : madeUp,
                folder != "" ? folder : log.Folder);
            if (!worked.TryGetValue(log.Session, out var places)) worked[log.Session] = places = new(StringComparer.OrdinalIgnoreCase);
            foreach (var (place, times) in log.Worked) places[place] = places.GetValueOrDefault(place) + times;
            foreach (var (id, message) in log.Messages)
                if (message.Day >= first && message.Day <= today)
                    messages[id] = messages.TryGetValue(id, out var known)
                        ? (known.Message with { Tokens = Tokens.Largest(known.Message.Tokens, message.Tokens), Write1h = Math.Max(known.Message.Write1h, message.Write1h) }, known.Session)
                        : (message, log.Session);
        }

        // Once counted in tokens, and once in money.
        var tokens = Group(messages.Values, about, worked, first, m => m.Tokens);
        var cost = Group(messages.Values, about, worked, first,
            m => prices != null && prices.TryGetValue(m.Model, out var price) ? price.Cost(m.Tokens, m.Write1h) : default);
        var unpriced = tokens.Models.Select(m => m.Model).Where(m => prices == null || !prices.ContainsKey(m)).ToList();
        return tokens with { Cost = cost, Unpriced = unpriced };
    }

    // Adds up one amount per message by model, session and day.
    private static Statistics Group(IEnumerable<(Message Message, string Session)> messages,
        Dictionary<string, (string Given, string MadeUp, string Folder)> about, Dictionary<string, Dictionary<string, int>> worked,
        DateOnly first, Func<Message, Tokens> amount)
    {
        var total = new Tokens();
        var models = new Dictionary<string, Tokens>();
        var sessions = new Dictionary<string, Tokens>();
        var days = new Tokens[DaysShown];
        foreach (var (message, session) in messages)
        {
            var one = amount(message);
            total += one;
            models[message.Model] = models.GetValueOrDefault(message.Model) + one;
            sessions[session] = sessions.GetValueOrDefault(session) + one;
            days[message.Day.DayNumber - first.DayNumber] += one;
        }

        return new(total,
            models.Select(m => new ModelUse(m.Key, m.Value)).OrderByDescending(m => m.Tokens.Total).ToList(),
            sessions.Select(s =>
            {
                var (given, madeUp, folder) = about[s.Key];
                var places = worked[s.Key].OrderByDescending(w => w.Value).Take(3).Select(w => w.Key).ToList();
                return new SessionUse(s.Key, given != "" ? given : madeUp, folder, s.Value, places);
            }).OrderByDescending(s => s.Tokens.Total).ToList(),
            days.Select((tokens, i) => new DayUse(first.AddDays(i), tokens)).ToList());
    }

    // Reads the lines added to a log since the last time. A half-written last line is left for next time.
    private void Update(FileInfo info, Log log, CancellationToken stop)
    {
        if (info.Length == log.Length) return;
        using var file = ReadOnlyFile.Open(info.FullName);
        // A file that became shorter was replaced, so it is read from the start.
        if (file.Length < log.Offset)
        {
            log.Offset = 0;
            log.Messages.Clear();
            log.Worked.Clear();
        }
        file.Position = log.Offset;

        // Read in pieces. A line can be several megabytes long; then the piece of memory grows until the line fits.
        // Not borrowed from .NET's shared store: that would keep the large ones for good.
        byte[] buffer = new byte[64 * 1024];
        int held = 0;
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            int got = file.Read(buffer, held, buffer.Length - held);
            if (got == 0) break;
            held += got;
            int start = 0;
            while (Array.IndexOf(buffer, (byte)'\n', start, held - start) is var end && end >= 0)
            {
                ReadLine(buffer.AsMemory(start, end - start), log);
                start = end + 1;
            }
            log.Offset += start;
            // Move the unfinished line to the front.
            held -= start;
            Buffer.BlockCopy(buffer, start, buffer, 0, held);
            if (held == buffer.Length) Array.Resize(ref buffer, buffer.Length * 2);
        }
        log.Length = file.Length;
    }

    // Notes in which project folder each file is that Claude opens or changes. Only the folder's name is kept.
    private static void NoteFiles(JsonElement message, Log log)
    {
        if (!message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array) return;
        foreach (var block in content.EnumerateArray())
        {
            if (block.ValueKind != JsonValueKind.Object || block.Text("type") != "tool_use"
                || !block.TryGetProperty("input", out var input) || input.ValueKind != JsonValueKind.Object) continue;
            string? folder = Path.GetDirectoryName(input.Text("file_path"));
            if (string.IsNullOrEmpty(folder)) continue;
            // Temporary folders say nothing about the project.
            string project = ProjectOf(folder);
            if (project == TemporaryFolders) continue;
            string name = project[(project.LastIndexOf('\\', project.Length - 2) + 1)..].TrimEnd('\\');
            log.Worked[name] = log.Worked.GetValueOrDefault(name) + 1;
        }
    }

    // Takes from one line what counts: the token numbers of one of Claude's messages, or the session's title.
    private void ReadLine(ReadOnlyMemory<byte> line, Log log)
    {
        var text = line.Span;
        // Most lines are neither, and telling that without unpacking them saves nearly all the work.
        bool usage = text.IndexOf("\"usage\""u8) >= 0;
        bool title = !usage && text.Length < 5000 && text.IndexOf("-title\""u8) >= 0;
        if (!usage && !title) return;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            string type = root.Text("type");
            if (type == "custom-title") log.GivenTitle = root.Text("customTitle");
            else if (type == "ai-title") log.MadeUpTitle = root.Text("aiTitle");
            if (type != "assistant" || !root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object) return;
            if (!message.TryGetProperty("usage", out var numbers)) return;
            NoteFiles(message, log);

            var tokens = new Tokens(numbers.Number("input_tokens"), numbers.Number("output_tokens"),
                numbers.Number("cache_creation_input_tokens"), numbers.Number("cache_read_input_tokens"));
            // Errors are written as messages too, with no tokens.
            if (tokens.Total == 0 || !DateTimeOffset.TryParse(root.Text("timestamp"), out var time)) return;
            string id = message.Text("id");
            if (id == "") id = root.Text("uuid");
            if (log.Folder == "") log.Folder = root.Text("cwd");

            string model = message.Text("model");
            if (!_models.TryGetValue(model, out var name)) _models[model] = name = model;
            long write1h = numbers.TryGetProperty("cache_creation", out var writes) ? writes.Number("ephemeral_1h_input_tokens") : 0;
            if (log.Messages.TryGetValue(id, out var known))
                (tokens, write1h) = (Tokens.Largest(known.Tokens, tokens), Math.Max(known.Write1h, write1h));
            log.Messages[id] = new(DateOnly.FromDateTime(time.LocalDateTime), name, tokens, write1h);
        }
        // Not a line this app understands; the next one may be fine.
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException) { }
    }
}
