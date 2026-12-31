// Keeps the token numbers of every day, and how often tools of MCP servers were called, in the app's own folder, one file per calendar month, because Claude Code deletes
// its logs after some weeks. Only numbers, dates, model names, session titles and folder names are kept, never what was
// written. Nothing is ever deleted from these files.
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VitalSignsStrip.Core;

// What one session used on one day with one model. "Over" is the size its messages exceeded (see UsageStore.Sizes), because
// some models cost more for long texts. "Messages" is how many of Claude's messages are added up here.
public sealed record UseRow(DateOnly Day, string Session, string Model, long Over, int Messages, long Input, long Output, long Write5m, long Write1h, long Read)
{
    [JsonIgnore] public Tokens Tokens => new(Input, Output, Write5m + Write1h, Read);
}

// How often one tool of an MCP server was called on one day, in all sessions. "Tool" is its full name, "mcp__server__tool".
public sealed record CallRow(DateOnly Day, string Tool, int Calls);

// A session's title, the folder it started in, and the project folders whose files it worked on most.
public sealed record SessionAbout(string Title, string Folder, IReadOnlyList<string> WorkedIn);

// One file. "Collected" is the day on which the logs were last read: every day before it is complete. "Calls" is missing in files of
// an earlier form.
public sealed record UsageMonth(int Version, DateOnly? Collected, Dictionary<string, SessionAbout> Sessions, List<UseRow> Use, List<CallRow>? Calls = null);

// All days that were ever noted. They are read once and kept in memory; what is new is merged in and saved.
public sealed class UsageStore
{
    // The form of the files. Raise it when more is to be kept from the logs: then all logs that still exist are read again
    // and the days they cover are filled anew, while older days stay as they are. 2: the calls of MCP servers.
    public const int Version = 2;

    // Message sizes in tokens at which prices are known to change.
    public static readonly long[] Sizes = [100_000, 200_000, 500_000];

    private readonly string _folder;
    private readonly SortedDictionary<DateOnly, List<UseRow>> _days = [];
    private readonly SortedDictionary<DateOnly, List<CallRow>> _calls = [];
    private readonly Dictionary<string, SessionAbout> _sessions = [];
    // The months whose files are out of date, and those still in an earlier form.
    private readonly HashSet<string> _changed = [], _outdated = [];
    private DateOnly? _savedOn;
    private bool _earlierDayChanged;

    // Every day before this one is complete, so older logs need not be read again. Null means: read all.
    public DateOnly? Collected { get; private set; }

    // The first day with any use.
    public DateOnly? FirstDay => _days.Count == 0 ? null : _days.Keys.First();

    // Reads all months. A file that can't be opened stops this with an error, so that it is never replaced by an emptier one.
    public UsageStore(string folder)
    {
        _folder = folder;
        if (!Directory.Exists(folder)) return;
        bool all = false;
        foreach (string path in Directory.EnumerateFiles(folder, "????-??.json").Order())
        {
            // Waits a moment if another program, such as a virus scanner, is using the file.
            if (OwnFile.Read(path) is not { } text) continue;
            UsageMonth? month = null;
            try { month = JsonSerializer.Deserialize<UsageMonth>(text); }
            catch (JsonException) { }
            if (month?.Use == null || month.Sessions == null)
            {
                // WARNING: renames one of the app's own files. It is damaged, so it is put aside, not deleted, and the
                // month is filled again from the logs as far as they still exist.
                File.Move(path, path + ".damaged", overwrite: true);
                all = true;
                continue;
            }
            foreach (var row in month.Use)
            {
                if (!_days.TryGetValue(row.Day, out var rows)) _days[row.Day] = rows = [];
                rows.Add(row);
            }
            foreach (var day in (month.Calls ?? []).GroupBy(c => c.Day)) _calls[day.Key] = day.ToList();
            foreach (var (id, about) in month.Sessions) _sessions[id] = about;
            if (month.Version < Version)
            {
                _outdated.Add(Path.GetFileNameWithoutExtension(path));
                all = true;
            }
            if (month.Collected > (Collected ?? DateOnly.MinValue)) Collected = month.Collected;
        }
        if (all) Collected = null;
    }

    // What is known about a session, or empty texts.
    public SessionAbout About(string session) => _sessions.GetValueOrDefault(session) ?? new("", "", []);

    // What was used from one day to another, both included.
    public IEnumerable<UseRow> Between(DateOnly first, DateOnly last) =>
        _days.Where(d => d.Key >= first && d.Key <= last).SelectMany(d => d.Value);

    // The first day on which a tool of an MCP server was called, and all calls from one day to another, both included.
    public DateOnly? FirstCall => _calls.Count == 0 ? null : _calls.Keys.First();
    public IEnumerable<CallRow> CallsBetween(DateOnly first, DateOnly last) =>
        _calls.Where(d => d.Key >= first && d.Key <= last).SelectMany(d => d.Value);

    // Takes in what the logs say. A day is replaced as a whole, and only if the logs know of more than was kept: when Claude
    // Code has deleted some of a day's logs, the rest adds up to less, and the kept numbers stay. Replacing whole days also
    // means that nothing counts twice. The same goes for the calls. "complete" says that every log needed was read.
    public void Merge(IEnumerable<UseRow> read, IEnumerable<CallRow> calls, IReadOnlyDictionary<string, SessionAbout> about, DateOnly today, bool complete)
    {
        foreach (var day in read.GroupBy(r => r.Day))
        {
            var rows = day.ToList();
            long before = _days.TryGetValue(day.Key, out var kept) ? kept.Sum(r => r.Tokens.Total) : 0, now = rows.Sum(r => r.Tokens.Total);
            string month = MonthOf(day.Key);
            // A day in an earlier form is filled anew also if the numbers are the same.
            if (now < before || now == before && !_outdated.Contains(month)) continue;
            _days[day.Key] = rows;
            _changed.Add(month);
            if (day.Key < today) _earlierDayChanged = true;
        }

        foreach (var day in calls.GroupBy(c => c.Day))
        {
            if (day.Sum(c => c.Calls) <= (_calls.TryGetValue(day.Key, out var kept) ? kept.Sum(c => c.Calls) : 0)) continue;
            _calls[day.Key] = day.ToList();
            _changed.Add(MonthOf(day.Key));
            if (day.Key < today) _earlierDayChanged = true;
        }

        var renamed = new HashSet<string>();
        foreach (var (id, latest) in about)
        {
            var known = About(id);
            // What the logs don't say (any more) stays as it was.
            var merged = new SessionAbout(latest.Title != "" ? latest.Title : known.Title, known.Folder != "" ? known.Folder : latest.Folder,
                latest.WorkedIn.Count > 0 ? latest.WorkedIn : known.WorkedIn);
            if (merged.Title == known.Title && merged.Folder == known.Folder && merged.WorkedIn.SequenceEqual(known.WorkedIn)) continue;
            _sessions[id] = merged;
            renamed.Add(id);
        }
        if (renamed.Count > 0)
            foreach (var (day, rows) in _days)
                if (rows.Any(r => renamed.Contains(r.Session))) _changed.Add(MonthOf(day));

        if (!complete) return;
        Collected = today;
        // Every log there is has now been read, so all files can be written in the present form.
        _changed.UnionWith(_outdated);
        _outdated.Clear();
    }

    // Writes the months that changed, once a day, or sooner if a day before today changed.
    // WARNING: replaces the app's own files in its own "usage" folder. The new text is written next to the old file first, so
    // a crash halfway cannot damage it. The present month goes last, because it says up to when everything is kept.
    public void SaveIfDue(DateOnly today)
    {
        if (_savedOn == today && !_earlierDayChanged) return;
        Directory.CreateDirectory(_folder);
        string present = MonthOf(today);
        foreach (string month in _changed.Where(m => m != present).Order().Append(present).ToList())
        {
            var use = _days.Where(d => MonthOf(d.Key) == month).SelectMany(d => d.Value)
                .OrderBy(r => r.Day).ThenBy(r => r.Session, StringComparer.Ordinal).ThenBy(r => r.Model, StringComparer.Ordinal).ThenBy(r => r.Over).ToList();
            var sessions = use.Select(r => r.Session).Distinct().ToDictionary(id => id, About);
            var calls = _calls.Where(d => MonthOf(d.Key) == month).SelectMany(d => d.Value.OrderBy(c => c.Tool, StringComparer.Ordinal)).ToList();
            // While an earlier form could not be brought up to date completely, the file keeps saying so.
            var file = new UsageMonth(_outdated.Contains(month) ? Version - 1 : Version, Collected, sessions, use, calls);
            OwnFile.Write(Path.Combine(_folder, month + ".json"), JsonSerializer.Serialize(file));
            _changed.Remove(month);
        }
        (_savedOn, _earlierDayChanged) = (today, false);
    }

    // The month of a day as it stands in the file's name, such as "2026-12".
    private static string MonthOf(DateOnly day) => day.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
}
