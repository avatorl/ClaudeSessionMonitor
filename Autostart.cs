// Starts the app automatically when the user signs in to Windows, through Windows' own list of startup programs.
// The list itself is the only record of this choice, so the setting always shows what will really happen.
using System.IO;
using System.Security;
using Microsoft.Win32;
using VitalSignsStrip.Core;

namespace VitalSignsStrip;

public static class Autostart
{
    // Added to the command in the list, so the app knows that Windows started it and opens as the small strip.
    public const string Argument = "--startup";

    private const string ListKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    // Here Windows remembers which startup programs the user switched off in Task Manager.
    private const string SwitchedOffKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    // What Windows runs at sign-in: this very file, wherever the user put it.
    private static string Command => $"\"{Environment.ProcessPath}\" {Argument}";

    // A plain-language message if the last change failed.
    public static string? Problem { get; private set; }

    // True if this copy of the app is in the list and not switched off in Task Manager.
    public static bool IsOn
    {
        get
        {
            try { return Command.Equals(EntryOf(Product.Id), StringComparison.OrdinalIgnoreCase) && !IsSwitchedOff(Product.Id); }
            catch (Exception e) when (IsRefusal(e)) { return false; }
        }
    }

    // WARNING: changes the Windows registry. Only this app's own entry, found by its fixed name, is written or removed,
    // and only for the current user. Other startup programs are never touched.
    public static void Set(bool on)
    {
        Problem = null;
        try
        {
            // Also removes an old "switched off" mark for this app; otherwise Windows would ignore the entry.
            Remove(Product.Id);
            if (!on) return;
            using var list = Registry.CurrentUser.CreateSubKey(ListKey);
            list.SetValue(Product.Id, Command);
        }
        catch (Exception e) when (IsRefusal(e))
        {
            Problem = "Windows did not allow changing the startup list. Your PC may be managed by an organization that blocks this. " +
                      $"(Details: {e.Message})";
        }
    }

    // Replaces the entry that the app made under its earlier name, so that it goes on starting with Windows after the update.
    // If the user had switched it off in Task Manager, the old entry only goes and no new one is made.
    // WARNING: changes the Windows registry, like Set. It does something only while there is an entry with the earlier name,
    // and removes that one only after the new one was written.
    public static void TakeOverEarlier()
    {
        try
        {
            if (EntryOf(Product.EarlierId) == null) return;
            if (!IsSwitchedOff(Product.EarlierId))
            {
                Set(true);
                if (Problem != null) return;
            }
            Remove(Product.EarlierId);
        }
        // Then the old entry stays. The next start tries again.
        catch (Exception e) when (IsRefusal(e)) { }
    }

    // The command that Windows' list holds under a name, or nothing if there is none.
    private static string? EntryOf(string name)
    {
        using var list = Registry.CurrentUser.OpenSubKey(ListKey);
        return list?.GetValue(name) as string;
    }

    // Whether the user switched this entry off in Task Manager. An odd first number in Windows' mark means that.
    private static bool IsSwitchedOff(string name)
    {
        using var marks = Registry.CurrentUser.OpenSubKey(SwitchedOffKey);
        return marks?.GetValue(name) is byte[] { Length: > 0 } mark && mark[0] % 2 != 0;
    }

    // WARNING: removes an entry and its "switched off" mark from the registry. Only called with the two names of this app.
    private static void Remove(string name)
    {
        using var list = Registry.CurrentUser.OpenSubKey(ListKey, writable: true);
        list?.DeleteValue(name, throwOnMissingValue: false);
        using var marks = Registry.CurrentUser.OpenSubKey(SwitchedOffKey, writable: true);
        marks?.DeleteValue(name, throwOnMissingValue: false);
    }

    // Whether an error means that Windows does not allow this, which is no fault of the app.
    private static bool IsRefusal(Exception e) => e is IOException or UnauthorizedAccessException or SecurityException;
}
