// The app's name and the folder for everything it saves, in one place. Until version 1.16.0 the app was called "Claude Session
// Monitor". What was saved under that name is taken over, so that nobody loses settings or usage numbers by updating.
using System.IO;

namespace VitalSignsStrip.Core;

public static class Product
{
    // The name as people read it, and the one used for files, folders and Windows' own lists.
    public const string Name = "Vital Signs Strip", Id = "VitalSignsStrip";
    // The same two under the earlier name.
    public const string EarlierName = "Claude Session Monitor", EarlierId = "ClaudeSessionMonitor";

    // The app's own folder. It is decided once, when it is first needed and not before, so that the tests never touch the real
    // one. While the earlier version is still running, its folder must stay where it is.
    public static string Folder => _folder ??= FolderIn(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), mayMove: !EarlierIsRunning());
    private static string? _folder;

    // The name of the signal by which a second start of the app finds the first one (see App.Start).
    public static string SignalOf(string id) => id + ".Show";

    // Whether the version with the earlier name is running. It is recognised by its signal, which exists only that long.
    public static bool EarlierIsRunning()
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(SignalOf(EarlierId), out var signal)) return false;
            signal.Dispose();
            return true;
        }
        // It runs as administrator, so Windows doesn't let this app open its signal. But the signal is there.
        catch (UnauthorizedAccessException) { return true; }
    }

    // Finds the app's folder in the place where programs keep their data.
    // WARNING: renames the folder of the earlier name, once, with everything in it. Nothing is copied, merged or deleted: it
    // only happens if there is no folder with the present name yet. If Windows refuses, for example because another program
    // is using a file in it, the app goes on with the folder as it is and tries again at the next start.
    public static string FolderIn(string place, bool mayMove = true)
    {
        string folder = Path.Combine(place, Id), earlier = Path.Combine(place, EarlierId);
        if (Directory.Exists(folder) || !Directory.Exists(earlier)) return folder;
        if (!mayMove) return earlier;
        try
        {
            Directory.Move(earlier, folder);
            return folder;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Directory.Exists(folder) ? folder : earlier; }
    }
}
