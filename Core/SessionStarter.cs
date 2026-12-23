// Starts new Claude Code sessions in Windows Terminal, and finds the folders the user worked in recently.
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace ClaudeSessionMonitor.Core;

public static class SessionStarter
{
    // Returns the folders of the user's latest prompts, newest first, leaving out folders that no longer exist.
    public static List<string> RecentFolders(string claudeFolder, int most)
    {
        var folders = new List<string>();
        foreach (string line in LastLines(Path.Combine(claudeFolder, "history.jsonl")).Reverse())
        {
            string folder;
            try
            {
                // Each line is one prompt. Only the folder is used, not the text of the prompt.
                using var doc = JsonDocument.Parse(line);
                folder = doc.RootElement.Text("project");
            }
            // The first line may be cut off, and the last one may be half written.
            catch (JsonException) { continue; }
            if (folder == "" || folders.Contains(folder, StringComparer.OrdinalIgnoreCase) || !Directory.Exists(folder)) continue;
            folders.Add(folder);
            if (folders.Count == most) break;
        }
        return folders;
    }

    // Reads the last part of the prompt history, which can grow large. Returns nothing if it can't be read.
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

    // Opens a new Windows Terminal window in the folder and starts Claude there. PowerShell 7 runs it, so the window stays
    // open with a prompt after Claude ends. The profile "PowerShell" gives the window its usual look; Windows Terminal
    // creates that profile for PowerShell 7 by itself, and uses the default profile if it is missing.
    // Fails with an exception if Windows Terminal can't be started.
    public static void Start(string folder)
    {
        var start = new ProcessStartInfo("wt.exe") { UseShellExecute = false };
        // Windows Terminal reads ";" as the start of its next command, unless it is marked with "\".
        string[] arguments = ["-w", "new", "new-tab", "-p", "PowerShell", "-d", folder.Replace(";", "\\;"), "pwsh.exe", "-NoLogo", "-NoExit", "-Command", "claude"];
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        RemoveClaudeVariables(start.Environment);
        using var process = Process.Start(start);
    }

    // Whether PowerShell 7 (pwsh.exe) is installed. The older PowerShell 5 that is part of Windows is never used.
    public static bool HasPowerShell7() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Any(folder => File.Exists(Path.Combine(folder, "pwsh.exe")));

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
