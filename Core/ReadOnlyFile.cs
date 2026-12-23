// The only place where the app opens Claude Code's files. Everything here is opened for reading only.
using System.IO;

namespace ClaudeSessionMonitor.Core;

public static class ReadOnlyFile
{
    // Opens a file for reading while letting Claude Code keep writing to, renaming or deleting it.
    public static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    // Returns the whole text of a small file.
    public static string ReadText(string path)
    {
        using var reader = new StreamReader(Open(path));
        return reader.ReadToEnd();
    }
}
