// The small program icons in the process list. Each is read once from the program's file, away from the window's thread,
// and then remembered for as long as the app runs.
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClaudeSessionMonitor.Core;

namespace ClaudeSessionMonitor;

public sealed class ProcessIcons
{
    // Program name -> its icon. An entry without a picture is one that is being read right now.
    private readonly Dictionary<string, ImageSource?> _icons = new(StringComparer.OrdinalIgnoreCase);

    // The icon of a program, or nothing if it has none or it has not been read yet. The window then draws its own.
    public ImageSource? Of(string name) => _icons.GetValueOrDefault(name);

    // Reads the icons that are not known yet, and returns whether there were any. Reading a file on a slow drive can take
    // a while, so it runs separately.
    public async Task<bool> Load(IEnumerable<ProcessUse> programs)
    {
        var missing = programs.Where(p => !_icons.ContainsKey(p.Name)).ToList();
        if (missing.Count == 0) return false;
        foreach (var program in missing) _icons[program.Name] = null;
        var found = await Task.Run(() => missing.Select(p => (p.Name, Icon: Read(p.Processes))).ToList());
        foreach (var (name, icon) in found) _icons[name] = icon;
        return true;
    }

    // The first icon in the file of one of the program's processes.
    private static ImageSource? Read(IReadOnlyList<ProcessKey> processes)
    {
        // Windows refuses to name the file of some processes; a few others of the same program are then tried.
        string path = processes.Take(4).Select(p => ProcessDetails.PathOf(p.Id)).FirstOrDefault(file => file != "") ?? "";
        // 32 dots wide is shown at 16, which stays sharp on screens with larger scaling. This reads the file directly,
        // without loading parts of Explorer into the app.
        if (path == "" || PrivateExtractIcons(path, 0, 32, 32, out IntPtr icon, out _, 1, 0) != 1 || icon == IntPtr.Zero) return null;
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
