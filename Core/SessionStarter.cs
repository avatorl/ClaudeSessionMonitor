// Starts new Claude Code sessions in Windows Terminal or reopens closed ones, and finds the folders and sessions the user
// worked in recently.
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace VitalSignsStrip.Core;

// A session that is no longer running but can be reopened. ClosedUtc is when its log was last written.
public sealed record ClosedSession(string Id, string Name, string Folder, DateTime ClosedUtc);

// Finds the folders and closed sessions for the two menus, and opens a terminal with Claude in it.
public static class SessionStarter
{
    // Returns the folders used last, newest first, leaving out folders that no longer exist.
    // The list of prompts only names the folder in which a session was started, also after the user moved the session to
    // another folder with /cd. The folder a session is in now is therefore taken from its log.
    public static List<string> RecentFolders(string claudeFolder, int most)
    {
        string[] projectFolders = ProjectFolders(claudeFolder);
        var prompts = RecentPrompts(claudeFolder).Where(p => p.Folder != "").ToList();
        // Each use of a folder: either a prompt with its folder, or a session's log, of which the folder is looked up later.
        var uses = prompts.Select(p => (p.When, p.Folder, Log: (string?)null, Known: new List<string>())).ToList();
        foreach (var session in prompts.GroupBy(p => p.SessionId, p => p.Folder))
            if (FindLog(projectFolders, session.Key) is string log)
                uses.Add((new DateTimeOffset(File.GetLastWriteTimeUtc(log)).ToUnixTimeMilliseconds(), "", log, session.Distinct().ToList()));

        var folders = new List<string>();
        var seenHomes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Newest first, so that only the few logs that are really needed are opened.
        foreach (var use in uses.OrderByDescending(u => u.When))
        {
            string? folder = use.Folder;
            if (use.Log != null)
            {
                // Logs in the same place belong to the same folder, so one that gave an answer is enough.
                string home = Path.GetDirectoryName(use.Log)!;
                if (seenHomes.Contains(home)) continue;
                folder = FolderOf(use.Log, use.Known);
                if (folder == null) continue;
                seenHomes.Add(home);
            }
            if (folders.Contains(folder, StringComparer.OrdinalIgnoreCase) || !Directory.Exists(folder)) continue;
            folders.Add(folder);
            if (folders.Count == most) break;
        }
        return folders;
    }

    // Returns the sessions closed last, newest first. Sessions whose log or folder no longer exists
    // are left out, because Claude can't reopen them. Claude Code deletes old logs by itself after some weeks.
    public static List<ClosedSession> ClosedSessions(string claudeFolder, IReadOnlySet<string> running, int most)
    {
        var found = new List<(string Id, string Log, string Folder, DateTime ClosedUtc)>();
        string[] projectFolders = ProjectFolders(claudeFolder);
        // One session can have prompts from several folders, if Claude moved to another one on the way.
        foreach (var prompts in RecentPrompts(claudeFolder).Where(p => p.Folder != "").GroupBy(p => p.SessionId, p => p.Folder))
        {
            // The number becomes part of a command. FindLog refuses anything that is not a proper session number.
            if (running.Contains(prompts.Key) || FindLog(projectFolders, prompts.Key) is not string log) continue;
            // Claude only finds a session again from the folder it belongs to.
            string folder = FolderOf(log, prompts) ?? prompts.First();
            if (!Directory.Exists(folder)) continue;
            found.Add((prompts.Key, log, folder, File.GetLastWriteTimeUtc(log)));
            // A session can work on long after its last prompt, so the order of the prompts isn't quite the order of closing.
            // Looking at some more than needed makes up for that.
            if (found.Count == most * 3) break;
        }
        return found.OrderByDescending(s => s.ClosedUtc).Take(most).Select(s => new ClosedSession(s.Id, TitleIn(s.Log), s.Folder, s.ClosedUtc)).ToList();
    }

    // Lists the folders in which Claude Code keeps its logs, one for each project folder.
    private static string[] ProjectFolders(string claudeFolder)
    {
        string projects = Path.Combine(claudeFolder, "projects");
        return Directory.Exists(projects) ? Directory.GetDirectories(projects) : [];
    }

    // Returns the log of a session, or nothing if there is none or if the text is not a proper session number.
    private static string? FindLog(string[] projectFolders, string sessionId) =>
        Guid.TryParseExact(sessionId, "D", out _)
            ? projectFolders.Select(p => Path.Combine(p, sessionId + ".jsonl")).FirstOrDefault(File.Exists)
            : null;

    // Returns the folder a session belongs to, or nothing if it can't be found out. The log is kept under that folder's
    // shortened name, which can't be turned back into the folder, only compared with folders known from elsewhere.
    private static string? FolderOf(string log, IEnumerable<string> promptFolders)
    {
        string home = Path.GetFileName(Path.GetDirectoryName(log)!);
        bool Fits(string folder) => home.Equals(ProjectName(folder), StringComparison.OrdinalIgnoreCase);

        // Usually it is a folder in which the user wrote a prompt.
        if (promptFolders.FirstOrDefault(Fits) is string known) return known;

        // After /cd it is not. The log then names it as the folder Claude works in ("cwd"). Claude may also have gone into
        // a folder inside it, so the folders above are compared too.
        foreach (string line in LastLines(log).Reverse())
        {
            if (!line.Contains("\"cwd\"", StringComparison.Ordinal)) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                for (string? folder = doc.RootElement.Text("cwd"); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
                    if (Fits(folder)) return folder;
            }
            // The first line may be cut off, and the last one may be half written.
            catch (JsonException) { }
        }
        return null;
    }

    // The name Claude Code gives the log folder of a project folder: every character other than a letter or digit becomes "-".
    private static string ProjectName(string folder) => string.Concat(folder.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-'));

    // Returns the session's title: the name the user gave it, or else the one Claude made up. Claude Code repeats both in
    // the log now and then, so the end of the log is enough.
    private static string TitleIn(string log)
    {
        string given = "", madeUp = "";
        foreach (string line in LastLines(log))
        {
            // Skip everything else unread; these logs contain very long lines.
            if (!line.Contains("-title\"", StringComparison.Ordinal) || line.Length > 5000) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                string type = doc.RootElement.Text("type");
                if (type == "custom-title") given = doc.RootElement.Text("customTitle");
                else if (type == "ai-title") madeUp = doc.RootElement.Text("aiTitle");
            }
            catch (JsonException) { }
        }
        return given != "" ? given : madeUp != "" ? madeUp : "Untitled session";
    }

    // Goes through the user's latest prompts, newest first: the session, folder and time (in milliseconds since
    // 1970) of each. The text is not used.
    private static IEnumerable<(string SessionId, string Folder, long When)> RecentPrompts(string claudeFolder)
    {
        foreach (string line in LastLines(Path.Combine(claudeFolder, "history.jsonl")).Reverse())
        {
            (string, string, long) prompt;
            try
            {
                using var doc = JsonDocument.Parse(line);
                prompt = (doc.RootElement.Text("sessionId"), doc.RootElement.Text("project"), doc.RootElement.Number("timestamp"));
            }
            // The first line may be cut off, and the last one may be half written.
            catch (JsonException) { continue; }
            yield return prompt;
        }
    }

    // Reads the last part of a file that can grow large. Returns nothing if it can't be read.
    private static string[] LastLines(string path)
    {
        const int most = 512 * 1024;
        try
        {
            using var file = ReadOnlyFile.Open(path);
            file.Position = Math.Max(0, file.Length - most);
            using var reader = new StreamReader(file, Encoding.UTF8);
            return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    // Starts Claude in a new Windows Terminal window, with a closed session if "reopen" holds the number of one.
    public static void Start(string folder, string? reopen = null) => Run(folder, reopen == null ? [] : ["--resume", reopen]);

    // Displays a running background session in a new Windows Terminal window. Closing the window leaves the session running.
    // "jobId" is the session's short number, which ClaudeReader has checked to hold only letters and digits.
    public static void Attach(string folder, string jobId) => Run(folder, ["attach", jobId]);

    // Opens a new Windows Terminal window in the folder and starts Claude there with the given
    // extra words. PowerShell 7 runs it, so the window stays open with a prompt after Claude ends. The profile
    // "PowerShell" gives the window its usual look; Windows Terminal creates that profile for PowerShell 7 by itself, and
    // uses the default profile if it is missing. Fails with an exception if one of the programs can't be found or started.
    // WARNING: starts a program, and PowerShell runs "claude" and the extra words as a command. A harmful text in place
    // of a number would be run too, so only session numbers that were checked are passed in. The folder is passed on as one
    // separate value and never becomes part of the command.
    private static void Run(string folder, string[] extra)
    {
        // Full paths, and a folder of Windows to start from: with only a name, Windows would first look in the app's own and
        // current folder, where a harmful file with that name could be waiting, for example among downloads.
        string terminal = FindProgram("wt.exe") ?? throw new FileNotFoundException("wt.exe was not found.");
        string powerShell = FindProgram("pwsh.exe") ?? throw new FileNotFoundException("pwsh.exe was not found.");
        var start = new ProcessStartInfo(terminal) { UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory };
        // Windows Terminal reads ";" as the start of its next command, unless it is marked with "\".
        string[] arguments = ["-w", "new", "new-tab", "-p", "PowerShell", "-d", folder.Replace(";", "\\;"), powerShell.Replace(";", "\\;"), "-NoLogo", "-NoExit", "-Command", "claude", .. extra];
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        RemoveClaudeVariables(start.Environment);
        using var process = Process.Start(start);
    }

    // Whether PowerShell 7 (pwsh.exe) is installed. The older PowerShell 5 that is part of Windows is never used.
    public static bool HasPowerShell7() => FindProgram("pwsh.exe") != null;

    // Returns the full path of a program in one of the folders that Windows searches for programs (PATH), or nothing.
    // Folders without a full path are passed over, because they would depend on the current folder.
    internal static string? FindProgram(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(folder => folder.Trim('"')).Where(Path.IsPathFullyQualified)
            .Select(folder => Path.Combine(folder, name)).FirstOrDefault(File.Exists);

    // If this app itself was started from within a Claude session, it carries that session's identification. A new
    // session must not inherit it, or it would take itself for a part of the old one. It also carries settings meant for
    // commands that Claude runs, such as "no colours" and "never ask for a password". Values that the user set
    // permanently in Windows are kept.
    internal static void RemoveClaudeVariables(IDictionary<string, string?> variables)
    {
        string[] alsoSetByClaude =
        [
            "AI_AGENT", "EDITOR", "GIT_EDITOR", "NoDefaultCurrentDirectoryInExePath", "NO_COLOR", "GCM_INTERACTIVE", "GIT_ASKPASS",
            "GIT_TERMINAL_PROMPT", "COREPACK_ENABLE_AUTO_PIN", "PYTHONIOENCODING", "PSExecutionPolicyPreference",
        ];
        if (!variables.ContainsKey("CLAUDECODE")) return;
        var permanent = new[] { EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine }
            .SelectMany(target => Environment.GetEnvironmentVariables(target).Cast<DictionaryEntry>())
            .Select(variable => (string)variable.Key)
            .Append("CLAUDE_CONFIG_DIR").ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string name in variables.Keys.ToList())
            if (!permanent.Contains(name) && (name.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase)
                                              || alsoSetByClaude.Contains(name, StringComparer.OrdinalIgnoreCase)))
                variables.Remove(name);
    }
}
