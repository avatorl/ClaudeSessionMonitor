// Notes unexpected errors in a small file of the app's own, so that they can be looked into later. It holds the time, the app's
// version and technical details, never what was written in a session, and it is never sent anywhere.
using System.IO;

namespace ClaudeSessionMonitor.Core;

public sealed class ErrorLog(string path)
{
    // Above the first size, in bytes, only the newest part of the second size is kept.
    public const int Largest = 200_000, Kept = 100_000;
    // The same error is noted again only after this time, so that one that comes every second does not fill the file.
    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(10);

    private readonly Lock _busy = new();
    private readonly Dictionary<string, Moment> _noted = [];

    // Notes an error and what the app was doing. This never fails: an error while noting an error helps nobody.
    // WARNING: writes to the app's own log and shortens it. The path is fixed and belongs to this app only.
    public void Note(string doing, Exception error)
    {
        try
        {
            lock (_busy)
            {
                string first = $"{doing} {error.GetType()} {error.Message}";
                if (_noted.TryGetValue(first, out var before) && Moment.Now - before < Pause) return;
                if (_noted.Count > 100) _noted.Clear();
                _noted[first] = Moment.Now;

                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string version = typeof(ErrorLog).Assembly.GetName().Version?.ToString(3) ?? "";
                string details = error.ToString();
                if (details.Length > 10_000) details = details[..10_000];
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  version {version}  {doing}\n{details}\n\n");
                if (new FileInfo(path).Length <= Largest) return;
                string all = File.ReadAllText(path);
                File.WriteAllText(path, all[^Math.Min(all.Length, Kept)..]);
            }
        }
        catch (Exception) { }
    }
}
