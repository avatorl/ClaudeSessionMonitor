// The small program icons in the process list and the programs' full names, such as "Desktop Window Manager" for "dwm".
// Each is read once from the program's file, away from the window's thread, and then remembered for as long as the app runs.
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VitalSignsStrip.Core;

namespace VitalSignsStrip;

public sealed class ProcessIcons
{
    // Program name -> its icon. An entry without a picture is one that is being read right now.
    private readonly Dictionary<string, ImageSource?> _icons = new(StringComparer.OrdinalIgnoreCase);

    // Program name -> the description in its file, for those that have one.
    private readonly Dictionary<string, string> _fullNames = new(StringComparer.OrdinalIgnoreCase);

    // Programs whose file could not be found, with the processes that were tried. A process may simply have ended too soon.
    private readonly Dictionary<string, HashSet<ProcessKey>> _notFound = new(StringComparer.OrdinalIgnoreCase);

    // The full name of a program, or nothing if its file has none or it has not been read yet.
    public string? FullNameOf(string name) => _fullNames.GetValueOrDefault(name);

    // The icon of a program, or nothing if it has none or it has not been read yet. The window then draws its own.
    public ImageSource? Of(string name) => _icons.GetValueOrDefault(name);

    // Reads the icons and full names that are not known yet, and returns whether there were any. Reading a file on a slow drive can take
    // a while, so it runs separately.
    public async Task<bool> Load(IEnumerable<ProcessUse> programs)
    {
        // A program whose file was not found is tried again once it has a new process.
        var missing = programs.Where(p => !_icons.ContainsKey(p.Name) || _notFound.TryGetValue(p.Name, out var tried) && !p.Processes.All(tried.Contains)).ToList();
        if (missing.Count == 0) return false;
        foreach (var program in missing)
        {
            _icons[program.Name] = null;
            // Until the answer is there, so that nothing is read twice at a time.
            _notFound[program.Name] = [.. program.Processes];
        }
        var found = await Task.Run(() => missing.Select(p => (p.Name, File: Read(p.Processes))).ToList());
        foreach (var (name, file) in found)
        {
            _icons[name] = file.Icon;
            // Found, so also a file without an icon need not be read again.
            if (file.Found) _notFound.Remove(name);
            // A description that only repeats the file's name adds nothing.
            if (file.FullName.Length > 0 && !file.FullName.Equals(name, StringComparison.OrdinalIgnoreCase)
                && !file.FullName.Equals(name + ".exe", StringComparison.OrdinalIgnoreCase)) _fullNames[name] = file.FullName;
        }
        return true;
    }

    // The first icon and the description in the file of one of the program's processes.
    private static (bool Found, ImageSource? Icon, string FullName) Read(IReadOnlyList<ProcessKey> processes)
    {
        // A process can have ended meanwhile; a few others of the same program are then tried.
        string path = processes.Take(4).Select(p => ProcessDetails.PathOf(p.Id)).FirstOrDefault(file => file != "") ?? "";
        // 32 dots wide is shown at 16, which stays sharp on screens with larger scaling. This reads the file directly,
        // without loading parts of Explorer into the app.
        if (path == "") return (false, null, "");
        return (true, IconIn(path), DescriptionOf(path));
    }

    // The description that Task Manager shows too, or an empty text if the file has none or can't be read.
    private static string DescriptionOf(string path)
    {
        try { return FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() ?? ""; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return ""; }
    }

    // The icon that a program file carries, or nothing if it has none.
    private static ImageSource? IconIn(string path)
    {
        if (PrivateExtractIcons(path, 0, 32, 32, out IntPtr icon, out _, 1, 0) != 1 || icon == IntPtr.Zero) return null;
        try { return Picture(icon); }
        // The icon from PrivateExtractIcons must be released by whoever asked for it.
        finally { DestroyIcon(icon); }
    }

    // Copies a Windows icon into a picture the window can show, also when it was made on another thread.
    private static ImageSource? Picture(IntPtr icon)
    {
        try
        {
            var picture = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            picture.Freeze();
            return picture;
        }
        // A damaged icon; the app's own is shown instead.
        catch (Exception e) when (e is ArgumentException or COMException or System.ComponentModel.Win32Exception) { return null; }
    }

    [DllImport("user32.dll", EntryPoint = "PrivateExtractIconsW", CharSet = CharSet.Unicode)]
    private static extern int PrivateExtractIcons(string file, int index, int width, int height, out IntPtr icon, out int id, int count, int flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
}
