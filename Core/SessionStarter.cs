// Starts new Claude Code sessions in Windows Terminal or reopens closed ones, and finds the folders and sessions the user
// worked in recently.
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace ClaudeSessionMonitor.Core;

// A session that is no longer running but can be reopened. ClosedUtc is when its log was last written.
public sealed record ClosedSession(string Id, string Name, string Folder, DateTime ClosedUtc);

public static class SessionStarter
{
    // Returns the folders of the user's latest prompts, newest first, leaving out folders that no longer exist.
    public static List<string> RecentFolders(string claudeFolder, int most)
    {
        var folders = new List<string>();
        foreach (var (_, folder) in RecentPrompts(claudeFolder))
        {
            if (folder == "" || folders.Contains(folder, StringComparer.OrdinalIgnoreCase) || !Directory.Exists(folder)) continue;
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
        string projects = Path.Combine(claudeFolder, "projects");
        if (!Directory.Exists(projects)) return [];
        string[] projectFolders = Directory.GetDirectories(projects);
        // One session can have prompts from several folders, if Claude moved to another one on the way.
        foreach (var prompts in RecentPrompts(claudeFolder).Where(p => p.Folder != "").GroupBy(p => p.SessionId, p => p.Folder))
        {
            // The number becomes part of a command, so anything that is not a proper session number is refused.
            if (!Guid.TryParseExact(prompts.Key, "D", out _) || running.Contains(prompts.Key)) continue;
            string? log = projectFolders.Select(p => Path.Combine(p, prompts.Key + ".jsonl")).FirstOrDefault(File.Exists);
            if (log == null) continue;
            // Claude only finds a session again from the folder it belongs to. The log is kept under that folder's name,
            // in which every character other than a letter or digit is replaced by "-".
            string home = Path.GetFileName(Path.GetDirectoryName(log)!);
            string folder = prompts.FirstOrDefault(f => home.Equals(ProjectName(f), StringComparison.OrdinalIgnoreCase)) ?? prompts.First();
            if (!Directory.Exists(folder)) continue;
            found.Add((prompts.Key, log, folder, File.GetLastWriteTimeUtc(log)));
            // A session can work on long after its last prompt, so the order of the prompts isn't quite the order of closing.
            // Looking at some more than needed makes up for that.
            if (found.Count == most * 3) break;
        }
        return found.OrderByDescending(s => s.ClosedUtc).Take(most).Select(s => new ClosedSession(s.Id, TitleIn(s.Log), s.Folder, s.ClosedUtc)).ToList();
    }

    // The name Claude Code gives the log folder of a project folder.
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

    // Goes through the user's latest prompts, newest first: the session and folder of each. The text is not used.
    private static IEnumerable<(string SessionId, string Folder)> RecentPrompts(string claudeFolder)
    {
        foreach (string line in LastLines(Path.Combine(claudeFolder, "history.jsonl")).Reverse())
        {
            (string, string) prompt;
            try
            {
                using var doc = JsonDocument.Parse(line);
                prompt = (doc.RootElement.Text("sessionId"), doc.RootElement.Text("project"));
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

    // Opens a new Windows Terminal window in the folder and starts Claude there, with a closed session if "reopen" holds
    // the number of one. PowerShell 7 runs it, so the window stays open with a prompt after Claude ends. The profile
    // "PowerShell" gives the window its usual look; Windows Terminal creates that profile for PowerShell 7 by itself, and
    // uses the default profile if it is missing. Fails with an exception if one of the programs can't be found or started.
    // WARNING: starts a program, and PowerShell runs "claude --resume <number>" as a command. A harmful text in place of the
    // number would be run too, so ClosedSessions only returns proper session numbers. The folder is passed on as one
    // separate value and never becomes part of the command.
    public static void Start(string folder, string? reopen = null)
    {
        // Full paths, and a folder of Windows to start from: with only a name, Windows would first look in the app's own and
        // current folder, where a harmful file with that name could be waiting, for example among downloads.
        string terminal = FindProgram("wt.exe") ?? throw new FileNotFoundException("wt.exe was not found.");
        string powerShell = FindProgram("pwsh.exe") ?? throw new FileNotFoundException("pwsh.exe was not found.");
        var start = new ProcessStartInfo(terminal) { UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory };
        // Windows Terminal reads ";" as the start of its next command, unless it is marked with "\".
        string[] arguments = ["-w", "new", "new-tab", "-p", "PowerShell", "-d", folder.Replace(";", "\\;"), powerShell.Replace(";", "\\;"), "-NoLogo", "-NoExit", "-Command", "claude"];
        if (reopen != null) arguments = [.. arguments, "--resume", reopen];
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        RemoveClaudeVariables(start.Environment);
        using var process = Process.Start(start);
    }

    // Whether PowerShell 7 (pwsh.exe) is installed. The older PowerShell 5 that is part of Windows is never used.
    public static bool HasPowerShell7() => FindProgram("pwsh.exe") != null;

    // Returns the full path of a program in one of the folders that Windows searches for programs (PATH), or nothing.
    // Folders without a full path are passed over, because they would depend on the current folder.
    private static string? FindProgram(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(folder => folder.Trim('"')).Where(Path.IsPathFullyQualified)
            .Select(folder => Path.Combine(folder, name)).FirstOrDefault(File.Exists);

    // If this app itself was started from within a Claude session, it carries that session's identification. A new
    // session must not inherit it, or it would take itself for a part of the old one. It also carries settings meant for
    // commands that Claude runs, such as "no colours" and "never ask for a password". Values that the user set
    // permanently in Windows are kept.
    private static void RemoveClaudeVariables(IDictionary<string, string?> variables)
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
