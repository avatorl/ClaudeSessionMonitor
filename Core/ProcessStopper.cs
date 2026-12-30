// Ends the processes the user chose to stop in the process list.
using System.ComponentModel;
using System.Diagnostics;

namespace VitalSignsStrip.Core;

public static class ProcessStopper
{
    // Parts of Windows without which the PC crashes or signs the user out. They are never stopped.
    private static readonly HashSet<string> Vital = new(StringComparer.OrdinalIgnoreCase)
        { "System", "Registry", "Secure System", "Memory Compression", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "dwm" };

    // Whether a program is one of those.
    public static bool IsVital(string name) => Vital.Contains(name);

    // WARNING: ends programs at once; what they have not saved is lost. It is only called after the user confirmed, and only
    // ends a process if it still has the start time it had then, because Windows reuses process numbers. The app itself is
    // left out. Returns how many could not be ended.
    public static int Stop(IEnumerable<ProcessKey> processes)
    {
        int failed = 0;
        foreach (var key in processes)
        {
            if (key.Id == Environment.ProcessId) continue;
            try
            {
                using var process = Process.GetProcessById((int)key.Id);
                if (process.StartTime.ToFileTimeUtc() == key.Started) process.Kill();
            }
            // It has ended by itself meanwhile, which is what was wanted.
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { }
            // Windows refuses, usually because it belongs to Windows or runs as administrator.
            catch (Win32Exception) { failed++; }
        }
        return failed;
    }

    // How many of these processes are still running. The start time tells an old process from a new one with the same number.
    public static int CountRunning(IEnumerable<ProcessKey> processes) => processes.Count(key =>
    {
        try
        {
            using var process = Process.GetProcessById((int)key.Id);
            return process.StartTime.ToFileTimeUtc() == key.Started;
        }
        // It has ended.
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
        // Windows does not tell the start time of a protected process, but it is there.
        catch (Win32Exception) { return true; }
    });
}
