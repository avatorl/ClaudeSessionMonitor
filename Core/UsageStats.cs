// Adds up how many tokens Claude used in the last days, in total, by model, by session and by day, and how often it called the tools
// of MCP servers. The numbers come from
// Claude Code's logs and are kept by UsageStore. Logs can be gigabytes together, so only those written since the last
// time are read, each once, and after that only what was added to it.
using System.IO;
using System.Text.Json;

namespace VitalSignsStrip.Core;

// The four kinds of tokens Claude Code notes for each of Claude's messages.
public readonly record struct Tokens(long Input, long Output, long CacheWrite, long CacheRead)
{
    public long Total => Input + Output + CacheWrite + CacheRead;

    // Adds up each kind by itself.
    public static Tokens operator +(Tokens a, Tokens b) =>
        new(a.Input + b.Input, a.Output + b.Output, a.CacheWrite + b.CacheWrite, a.CacheRead + b.CacheRead);

    // The larger of each kind. One message is noted on several lines, and an earlier line can hold a smaller number.
    public static Tokens Largest(Tokens a, Tokens b) =>
        new(Math.Max(a.Input, b.Input), Math.Max(a.Output, b.Output), Math.Max(a.CacheWrite, b.CacheWrite), Math.Max(a.CacheRead, b.CacheRead));
}

// "Days" holds the use on each of the days shown.
public sealed record ModelUse(string Model, Tokens Tokens, IReadOnlyList<Tokens> Days);
// "WorkedIn" names the project folders whose files the session worked on most, at most three. "Days" are the days on which it used
// anything, in their order, counted from the first day shown.
public sealed record SessionUse(string Id, string Title, string Folder, Tokens Tokens, IReadOnlyList<string> WorkedIn, IReadOnlyList<int> Days);
// What was used on one day.
public sealed record DayUse(DateOnly Day, Tokens Tokens);

// The result: models and sessions with the biggest first, and every one of the days, also those without any use.
// "Cost" holds the same in millionths of a dollar in place of tokens, and "Unpriced" the models whose use it leaves out
// because their price is not known. "Missing" holds what was used of those, in tokens, so that an amount that is not known
// can be told from one that is zero.
public sealed record Statistics(Tokens Total, IReadOnlyList<ModelUse> Models, IReadOnlyList<SessionUse> Sessions, IReadOnlyList<DayUse> Days,
    Statistics? Cost = null, IReadOnlyList<string>? Unpriced = null, Statistics? Missing = null);

// "storeFolder" is the app's own folder for the numbers it keeps.
public sealed class UsageStats(string claudeFolder, string storeFolder)
{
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
        // The calls of tools of MCP servers, by the number of the call.
        public readonly Dictionary<string, (DateOnly Day, string Tool)> Calls = [];
        // How often a file in each project folder was opened or changed.
        public readonly Dictionary<string, int> Worked = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly Dictionary<string, Log> _logs = new(StringComparer.OrdinalIgnoreCase);
    // Each name of a model or tool is kept only once, not once per message.
    private readonly Dictionary<string, string> _names = [];
    private UsageStore? _store;

    // The first day with any use that is known.
    public DateOnly? FirstDay => _store?.FirstDay;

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

    // Reads what is new in the logs into the store, and saves it when that is due. Takes seconds the first time, so it must
    // not run on the window's thread, and only one call may run at a time. Returns what went wrong with saving, or null.
    public string? Collect(DateOnly today, CancellationToken stop = default)
    {
        _store ??= new(storeFolder);
        // A log not written since the last complete day can't hold anything new. A day is added to spare, for time zones.
        var since = _store.Collected?.AddDays(-1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Local).ToUniversalTime() ?? DateTime.MinValue;
        bool complete = true;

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
            try { Update(file, log, stop); }
            // Gone since the list was made, so there is nothing to wait for.
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
            // A file that is busy is tried again next time. Until then its day does not count as complete.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { complete = false; }
        }
        var read = ordered.Select(f => _logs[f.File.FullName]).ToList();
        var (rows, about) = Rows(read, today);
        _store.Merge(rows, Calls(read, today), about, today, complete);
        try { _store.SaveIfDue(today); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
        return null;
    }

    // Forgets what was read, to free memory. The next call starts from the saved files.
    public void Forget()
    {
        _logs.Clear();
        _names.Clear();
        _store = null;
    }

    // The calls of MCP servers in this many days, the last of which is "today".
    public ServerCalls CallsOf(DateOnly today, int days) => new(_store?.FirstCall, _store?.CallsBetween(today.AddDays(1 - days), today).ToList() ?? []);

    // Counts the calls in the logs by day and tool. A call counts once, however many logs repeat it.
    private static List<CallRow> Calls(List<Log> logs, DateOnly today)
    {
        var all = new Dictionary<string, (DateOnly Day, string Tool)>();
        foreach (var log in logs)
            foreach (var (id, call) in log.Calls)
                if (call.Day <= today) all.TryAdd(id, call);
        return all.Values.GroupBy(c => c).Select(g => new CallRow(g.Key.Day, g.Key.Tool, g.Count())).ToList();
    }

    // Adds up what is in the store for this many days, the last of which is "today". Once counted in tokens, and once in money.
    public Statistics Summarize(DateOnly today, int days, IReadOnlyDictionary<string, ModelPrice>? prices = null)
    {
        var first = today.AddDays(1 - days);
        var rows = _store?.Between(first, today).ToList() ?? [];
        var tokens = Group(rows, first, days, r => r.Tokens);
        var cost = Group(rows, first, days, r => prices != null && prices.TryGetValue(r.Model, out var price) ? price.Cost(r) : default);
        var unpriced = tokens.Models.Select(m => m.Model).Where(m => prices == null || !prices.ContainsKey(m)).ToList();
        var missing = Group(rows, first, days, r => prices != null && prices.ContainsKey(r.Model) ? default : r.Tokens);
        return tokens with { Cost = cost, Unpriced = unpriced, Missing = missing };
    }

    // Adds up the messages by day, session, model and size, with what is known about the sessions. A message counts once,
    // however many logs and lines repeat it.
    private static (List<UseRow> Rows, Dictionary<string, SessionAbout> About) Rows(IEnumerable<Log> logs, DateOnly today)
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
                if (message.Day <= today)
                    messages[id] = messages.TryGetValue(id, out var known)
                        ? (known.Message with { Tokens = Tokens.Largest(known.Message.Tokens, message.Tokens), Write1h = Math.Max(known.Message.Write1h, message.Write1h) }, known.Session)
                        : (message, log.Session);
        }

        var rows = messages.Values
            .GroupBy(m => (m.Message.Day, m.Session, m.Message.Model, Over: SizeOf(m.Message.Tokens)))
            .Select(g =>
            {
                var sum = g.Aggregate(new Tokens(), (sum, one) => sum + one.Message.Tokens);
                // The part kept for an hour can't be more than the whole.
                long write1h = g.Sum(m => Math.Clamp(m.Message.Write1h, 0, m.Message.Tokens.CacheWrite));
                return new UseRow(g.Key.Day, g.Key.Session, g.Key.Model, g.Key.Over, g.Count(), sum.Input, sum.Output, sum.CacheWrite - write1h, write1h, sum.CacheRead);
            }).ToList();
        return (rows, about.ToDictionary(a => a.Key, a => new SessionAbout(a.Value.Given != "" ? a.Value.Given : a.Value.MadeUp, a.Value.Folder,
            worked[a.Key].OrderByDescending(w => w.Value).ThenBy(w => w.Key, StringComparer.Ordinal).Take(3).Select(w => w.Key).ToList())));

        // The largest of the sizes that the text sent with a message exceeded, or 0.
        static long SizeOf(Tokens t) => UsageStore.Sizes.LastOrDefault(size => t.Input + t.CacheWrite + t.CacheRead > size);
    }

    // Adds up one amount per row by model, session and day.
    private Statistics Group(List<UseRow> rows, DateOnly first, int count, Func<UseRow, Tokens> amount)
    {
        var total = new Tokens();
        var models = new Dictionary<string, Tokens[]>();
        var sessions = new Dictionary<string, (Tokens Tokens, SortedSet<int> Days)>();
        var days = new Tokens[count];
        foreach (var row in rows)
        {
            var one = amount(row);
            total += one;
            int day = row.Day.DayNumber - first.DayNumber;
            var (sum, used) = sessions.TryGetValue(row.Session, out var known) ? known : (default, []);
            used.Add(day);
            sessions[row.Session] = (sum + one, used);
            days[day] += one;
            if (!models.TryGetValue(row.Model, out var daily)) models[row.Model] = daily = new Tokens[count];
            daily[day] += one;
        }

        return new(total,
            models.Select(m => new ModelUse(m.Key, m.Value.Aggregate(new Tokens(), (sum, one) => sum + one), m.Value)).OrderByDescending(m => m.Tokens.Total).ToList(),
            sessions.Select(s => _store!.About(s.Key) is var about ? new SessionUse(s.Key, about.Title, about.Folder, s.Value.Tokens, about.WorkedIn, s.Value.Days.ToList()) : null!)
                .OrderByDescending(s => s.Tokens.Total).ToList(),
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
            log.Calls.Clear();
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

    // Notes which tools of MCP servers Claude calls, and in which project folder each file is that it opens or changes. Only the names
    // of the tool and of the folder are kept.
    private void NoteTools(JsonElement message, DateOnly? day, Log log)
    {
        if (!message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array) return;
        foreach (var block in content.EnumerateArray())
        {
            if (block.ValueKind != JsonValueKind.Object || block.Text("type") != "tool_use") continue;
            if (day is { } when && block.Text("name") is var tool && tool.StartsWith("mcp__", StringComparison.Ordinal) && block.Text("id") is { Length: > 0 } call)
                log.Calls[call] = (when, Kept(tool));
            if (!block.TryGetProperty("input", out var input) || input.ValueKind != JsonValueKind.Object) continue;
            string? folder = Path.GetDirectoryName(input.Text("file_path"));
            if (string.IsNullOrEmpty(folder)) continue;
            // Temporary folders say nothing about the project.
            string project = ProjectOf(folder);
            if (project == TemporaryFolders) continue;
            string name = project[(project.LastIndexOf('\\', project.Length - 2) + 1)..].TrimEnd('\\');
            log.Worked[name] = log.Worked.GetValueOrDefault(name) + 1;
        }
    }

    // The same text as one that is already in memory, if there is one.
    private string Kept(string name) => _names.TryGetValue(name, out var kept) ? kept : _names[name] = name;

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
            bool dated = DateTimeOffset.TryParse(root.Text("timestamp"), out var time);
            NoteTools(message, dated ? DateOnly.FromDateTime(time.LocalDateTime) : null, log);

            var tokens = new Tokens(numbers.Number("input_tokens"), numbers.Number("output_tokens"),
                numbers.Number("cache_creation_input_tokens"), numbers.Number("cache_read_input_tokens"));
            // Errors are written as messages too, with no tokens.
            if (tokens.Total == 0 || !dated) return;
            string id = message.Text("id");
            if (id == "") id = root.Text("uuid");
            if (log.Folder == "") log.Folder = root.Text("cwd");

            string name = Kept(message.Text("model"));
            long write1h = numbers.TryGetProperty("cache_creation", out var writes) ? writes.Number("ephemeral_1h_input_tokens") : 0;
            if (log.Messages.TryGetValue(id, out var known))
                (tokens, write1h) = (Tokens.Largest(known.Tokens, tokens), Math.Max(known.Write1h, write1h));
            log.Messages[id] = new(DateOnly.FromDateTime(time.LocalDateTime), name, tokens, write1h);
        }
        // Not a line this app understands; the next one may be fine.
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException) { }
    }
}
