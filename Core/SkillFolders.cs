// What the skills view needs to know about project folders: which files hold a folder's own skill settings, and whether Git
// would include the personal one in a commit.
using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace VitalSignsStrip.Core;

public static class SkillFolders
{
    // The user's own settings for a folder. Claude Code's /skills command writes here, and so does this app.
    public static string OwnFile(string folder) => Path.Combine(folder, ".claude", "settings.local.json");
    // The settings of a project that everyone who works on it shares. They are only read.
    public static string SharedFile(string folder) => Path.Combine(folder, ".claude", "settings.json");

    // The main folder of the Git repository that a folder is in, or nothing if it is in none.
    public static string? Repository(string folder)
    {
        for (string? at = folder; !string.IsNullOrEmpty(at); at = Path.GetDirectoryName(at))
            if (Path.Exists(Path.Combine(at, ".git"))) return at;
        return null;
    }

    // Whether what Claude Code installed for a project also counts for sessions in another folder: only in the very same
    // folder, or in any folder of the same Git repository (tested with Claude Code 2.1.358).
    public static bool SameProject(string project, string folder)
    {
        // The top folder of the repository a folder is in, or the folder itself.
        static string Main(string f) => (Repository(f.TrimEnd('\\', '/')) ?? f).TrimEnd('\\', '/');
        return Main(project).Equals(Main(folder), StringComparison.OrdinalIgnoreCase);
    }

    // Whether the folder is in a Git repository that does not ignore the user's own settings, so that they could be
    // committed by accident. Asks Git, which only looks. Without Git, or without an answer, there is no warning.
    public static bool CouldBeCommitted(string folder)
    {
        if (Repository(folder) == null) return false;
        try
        {
            // A repository can name a program that Git starts to look for changes. That is switched off here.
            var ask = new ProcessStartInfo("git") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string part in new[] { "-c", "core.fsmonitor=false", "-C", folder, "check-ignore", "-q", ".claude/settings.local.json" }) ask.ArgumentList.Add(part);
            using var git = Process.Start(ask);
            if (git == null) return false;
            if (!git.WaitForExit(3000)) { git.Kill(); return false; }
            // 0 means ignored, 1 not ignored, and anything else that Git could not say.
            return git.ExitCode == 1;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { return false; }
    }
}
