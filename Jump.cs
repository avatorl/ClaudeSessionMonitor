// Brings the window of a session in a terminal or editor to the front. Each method returns what went wrong, or null.
using System.Diagnostics;
using System.Runtime.InteropServices;

static class Jump
{
    public static string? To(int pid)
    {
        try
        {
            return OperatingSystem.IsMacOS() ? Mac(pid) : OperatingSystem.IsWindows() ? Windows(pid) : Linux(pid);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or ArgumentException)
        {
            return e.Message;
        }
    }

    // The arguments are passed one by one, never through a shell.
    static (int Code, string Output, string Error) Run(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output.Trim(), error.Result.Trim());
    }

    // The programs that started this one, nearest first.
    public static List<string> Parents(int pid)
    {
        var names = new List<string>();
        for (int i = 0; i < 20 && pid > 1; i++)
        {
            var parts = Run("ps", "-o", "ppid=,comm=", "-p", $"{pid}").Output.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !int.TryParse(parts[0], out int parent)) break;
            if (i > 0) names.Add(parts[1].Trim());
            pid = parent;
        }
        return names;
    }

    // Terminal and iTerm can be asked for the tab that has the session's tty. Other programs are only brought to the front.
    static string? Mac(int pid)
    {
        var parents = Parents(pid);
        string tty = "/dev/" + Run("ps", "-o", "tty=", "-p", $"{pid}").Output;
        if (parents.Any(p => p.Contains("iTerm", StringComparison.Ordinal))) return Script(ITerm, tty);
        if (parents.Any(p => p.EndsWith("/Terminal.app/Contents/MacOS/Terminal", StringComparison.Ordinal))) return Script(Terminal, tty);
        var app = parents.LastOrDefault(p => p.Contains(".app/", StringComparison.Ordinal));
        if (app == null) return "Can't find its window (tmux and background sessions have none of their own).";
        var opened = Run("open", app[..(app.IndexOf(".app/", StringComparison.Ordinal) + 4)]);
        return opened.Code == 0 ? null : opened.Error;
    }

    static string? Script(string script, string tty)
    {
        var result = Run("osascript", "-e", script, tty);
        return result.Code != 0 ? result.Error : result.Output == "found" ? null : "Its tab was not found.";
    }

    const string Terminal = """
        on run argv
            tell application "Terminal"
                repeat with w in windows
                    repeat with t in tabs of w
                        if tty of t is item 1 of argv then
                            set selected of t to true
                            set index of w to 1
                            activate
                            return "found"
                        end if
                    end repeat
                end repeat
            end tell
        end run
        """;

    const string ITerm = """
        on run argv
            tell application "iTerm"
                repeat with w in windows
                    repeat with t in tabs of w
                        repeat with s in sessions of t
                            if tty of s is item 1 of argv then
                                select w
                                select t
                                select s
                                activate
                                return "found"
                            end if
                        end repeat
                    end repeat
                end repeat
            end tell
        end run
        """;

    // shortcut: brings the window to the front but does not pick the tab; that needs Windows' accessibility interface.
    static string? Windows(int pid)
    {
        // $pid is taken by PowerShell itself. The number is a whole number, so it can't smuggle in a command.
        var parents = Run("powershell", "-NoProfile", "-Command",
            $"$id={pid}; while($id -gt 0 -and $n++ -lt 20){{ $id=(Get-CimInstance Win32_Process -Filter \"ProcessId=$id\").ParentProcessId; $id }}");
        foreach (string line in parents.Output.Split('\n'))
        {
            if (!int.TryParse(line.Trim(), out int id) || id <= 0) continue;
            try
            {
                using var process = Process.GetProcessById(id);
                var window = process.MainWindowHandle;
                if (window == IntPtr.Zero || process.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase)) continue;
                if (IsIconic(window)) ShowWindowAsync(window, 9 /* restore */);
                return SetForegroundWindow(window) ? null : "Windows did not let the window come to the front.";
            }
            // That program has ended.
            catch (ArgumentException) { }
        }
        return "Can't find its window.";
    }

    // shortcut: needs xdotool and X11; Wayland has no common way to do this.
    static string? Linux(int pid)
    {
        for (int i = 0; i < 20; i++)
        {
            string stat = File.ReadAllText($"/proc/{pid}/stat");
            // The name in brackets may hold spaces, so count from its end.
            pid = int.Parse(stat[(stat.LastIndexOf(')') + 2)..].Split(' ')[1]);
            if (pid <= 1) break;
            if (Run("xdotool", "search", "--onlyvisible", "--pid", $"{pid}", "windowactivate").Code == 0) return null;
        }
        return "Can't find its window.";
    }

    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
}
