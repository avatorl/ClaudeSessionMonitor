// Starts the strip when the user signs in: a registry value on Windows, a small file on macOS and Linux.
using System.Security;
using Microsoft.Win32;

static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "VitalSignsStripCrossPlatform";

    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string FileIn(string home) => OperatingSystem.IsMacOS()
        ? Path.Combine(home, "Library", "LaunchAgents", Name + ".plist")
        : Path.Combine(home, ".config", "autostart", Name + ".desktop");

    // How this app was started: by its own program file, or by "dotnet" with the app's file.
    static string[] Command()
    {
        string program = Environment.ProcessPath!;
        return Path.GetFileNameWithoutExtension(program) == "dotnet" ? [program, typeof(Autostart).Assembly.Location] : [program];
    }

    public static bool IsOn()
    {
        if (!OperatingSystem.IsWindows()) return File.Exists(FileIn(Home));
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(Name) != null;
    }

    public static void Set(bool on, string? home = null)
    {
        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (on) key.SetValue(Name, string.Join(' ', Command().Select(part => $"\"{part}\"")));
            else key.DeleteValue(Name, false);
            return;
        }
        string file = FileIn(home ?? Home);
        if (!on) { File.Delete(file); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, OperatingSystem.IsMacOS()
            ? $"""
               <?xml version="1.0" encoding="UTF-8"?>
               <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
               <plist version="1.0">
               <dict>
                   <key>Label</key><string>{Name}</string>
                   <key>ProgramArguments</key>
                   <array>{string.Concat(Command().Select(part => $"<string>{SecurityElement.Escape(part)}</string>"))}</array>
                   <key>RunAtLoad</key><true/>
               </dict>
               </plist>

               """
            : $"[Desktop Entry]\nType=Application\nName=Vital Signs Strip\nExec={string.Join(' ', Command().Select(part => $"\"{part}\""))}\n");
    }
}
