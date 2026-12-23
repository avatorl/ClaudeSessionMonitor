// Starts the app automatically when the user signs in to Windows, through Windows' own list of startup programs.
// The list itself is the only record of this choice, so the setting always shows what will really happen.
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace ClaudeSessionMonitor;

public static class Autostart
{
    // Added to the command in the list, so the app knows that Windows started it and opens as the small strip.
    public const string Argument = "--startup";

    private const string EntryName = "ClaudeSessionMonitor";
    private const string ListKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    // Here Windows remembers which startup programs the user switched off in Task Manager.
    private const string SwitchedOffKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    private static string Command => $"\"{Environment.ProcessPath}\" {Argument}";

    // A plain-language message if the last change failed.
    public static string? Problem { get; private set; }

    // True if this copy of the app is in the list and not switched off in Task Manager.
    public static bool IsOn
    {
        get
        {
            try
            {
                using var list = Registry.CurrentUser.OpenSubKey(ListKey);
                if (!Command.Equals(list?.GetValue(EntryName) as string, StringComparison.OrdinalIgnoreCase)) return false;
                using var switchedOff = Registry.CurrentUser.OpenSubKey(SwitchedOffKey);
                // An odd first number means "switched off".
                return switchedOff?.GetValue(EntryName) is not byte[] { Length: > 0 } mark || mark[0] % 2 == 0;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException) { return false; }
        }
    }

    // WARNING: changes the Windows registry. Only this app's own entry, found by its fixed name, is written or removed,
    // and only for the current user. Other startup programs are never touched.
    public static void Set(bool on)
    {
        Problem = null;
        try
        {
            using var list = Registry.CurrentUser.CreateSubKey(ListKey);
            if (on) list.SetValue(EntryName, Command);
            else list.DeleteValue(EntryName, throwOnMissingValue: false);

            // Also remove an old "switched off" mark for this app; otherwise Windows would ignore the entry.
            using var switchedOff = Registry.CurrentUser.OpenSubKey(SwitchedOffKey, writable: true);
            switchedOff?.DeleteValue(EntryName, throwOnMissingValue: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            Problem = "Windows did not allow changing the startup list. Your PC may be managed by an organization that blocks this. " +
                      $"(Details: {e.Message})";
        }
    }
}
