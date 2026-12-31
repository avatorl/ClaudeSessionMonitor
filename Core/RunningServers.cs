// Finds the running copies of an MCP server and their memory. Every Claude Code session starts its own copy of each server that
// runs on this PC, so three open sessions mean three copies. A server is recognised by the command it was started with. Such a
// command can hold private things, so it is only compared, and never shown or kept.
using System.IO;
using System.Text.RegularExpressions;

namespace VitalSignsStrip.Core;

public sealed class RunningServers
{
    private readonly ILookup<long, RunningProcess> _startedBy;
    // What the sessions started themselves, with the plain form of the command. Only used while the servers are looked for.
    private readonly List<(RunningProcess Process, string Command)> _ofSessions;

    // "Sessions" are the process numbers of the open sessions, and "commandOf" tells the command of a process.
    public RunningServers(IReadOnlyList<RunningProcess> all, IReadOnlySet<long> sessions, Func<long, string> commandOf)
    {
        _startedBy = all.ToLookup(p => p.Starter);
        _ofSessions = all.Where(p => sessions.Contains(p.Id)).SelectMany(StartedBy).Select(p => (p, Plain(commandOf(p.Id)))).ToList();
    }

    // The same for this PC as it is now. The names of the files in Claude Code's folder "sessions" are the process numbers.
    public static RunningServers Now(string claudeFolder)
    {
        var sessions = new HashSet<long>();
        try
        {
            foreach (string file in Directory.EnumerateFiles(Path.Combine(claudeFolder, "sessions"), "*.json"))
                if (long.TryParse(Path.GetFileNameWithoutExtension(file), out long id)) sessions.Add(id);
        }
        // Without this folder there are no sessions. If it can't be read, the copies are simply not shown.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return new(sessions.Count == 0 ? [] : ProcessMeter.Now(), sessions, ProcessDetails.CommandOf);
    }

    // How many copies of a server run, and the memory of all of them together, with everything they started themselves.
    public (int Count, long Memory) Of(string command, IReadOnlyList<string> arguments)
    {
        var copies = _ofSessions.Where(s => IsStart(s.Command, command, arguments)).ToList();
        return (copies.Count, copies.Sum(c => MemoryOf(c.Process, 0)));
    }

    // A placeholder in a command, such as "${KEY}". It was replaced at the start, so only what stands around it can be compared.
    private static readonly Regex Placeholder = new(@"\$\{[^}]*\}");

    // Whether a process was started as this server. Claude Code often starts one through the Windows command prompt, as in
    // "cmd.exe /d /e:on /s /c "server --start"", so what stands before the server's own command is passed over then.
    private static bool IsStart(string started, string command, IReadOnlyList<string> arguments)
    {
        string name = Plain(Path.GetFileNameWithoutExtension(command));
        if (name == "") return false;
        if (name != "cmd") started = Regex.Replace(started, @"^([a-z]:)?([^:]*\\)?cmd(\.exe)? (/[\w:]+ )*/c ", "");
        return Regex.IsMatch(started, @"^([a-z]:)?([^:]*\\)?" + Regex.Escape(name) + @"(\.\w+)?( |$)")
            && arguments.SelectMany(a => Placeholder.Split(a)).All(a => started.Contains(Plain(a)))
            // The command prompt runs all kinds of things, so its options, such as "/c", say nothing by themselves.
            && (name != "cmd" || arguments.Any(a => !Regex.IsMatch(a, @"^/[\w:]+$") && Placeholder.Replace(a, "") != ""));
    }

    // A command without quotation marks, without the signs that protect them, and with single spaces.
    private static string Plain(string command) => Regex.Replace(command.Replace("\"", "").Replace("^", ""), @"\s+", " ").Trim().ToLowerInvariant();

    // What a process started. Windows gives the numbers of ended processes to new ones, so only a younger process counts.
    private IEnumerable<RunningProcess> StartedBy(RunningProcess starter) => _startedBy[starter.Id].Where(p => p.Started >= starter.Started && p.Id != starter.Id);

    // The memory of a process and of all that stand behind it. The limit only makes sure that this always ends.
    private long MemoryOf(RunningProcess process, int depth) => process.Memory + (depth > 16 ? 0 : StartedBy(process).Sum(p => MemoryOf(p, depth + 1)));
}
