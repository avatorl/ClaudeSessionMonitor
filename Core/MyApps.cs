// Picks out of the process list the programs that run from the user's own folder, such as the apps they build.
namespace ClaudeSessionMonitor.Core;

public static class MyApps
{
    // Whether a file lies in the folder or somewhere below it. An empty folder holds nothing.
    public static bool IsInside(string file, string folder)
    {
        string start = folder.TrimEnd('\\', '/');
        return start.Length > 0 && file.StartsWith(start + "\\", StringComparison.OrdinalIgnoreCase);
    }

    // The programs with only their processes from the folder, and their use added up from those. A program without any is
    // left out. "fileOf" tells which file a process runs from.
    public static List<ProcessUse> Of(IEnumerable<ProcessUse> programs, string folder, Func<ProcessKey, string> fileOf)
    {
        var mine = new List<ProcessUse>();
        foreach (var program in programs)
        {
            var own = program.Parts.Where(part => IsInside(fileOf(part.Key), folder)).Select(part => part.Key.Id).ToHashSet();
            // Python's own environments in a project folder only hold a small starter, which runs the real "python" from
            // elsewhere. So a process with the same name, started by one of the folder, belongs to it too.
            var parts = program.Parts.Where(part => own.Contains(part.Key.Id) || part.Starters.Count > 0 && own.Contains(part.Starters[0].Id)).ToList();
            if (parts.Count == 0) continue;
            mine.Add((program with
            {
                Count = parts.Count,
                Cpu = parts.Any(part => part.Cpu != null) ? parts.Sum(part => part.Cpu ?? 0) : null,
                Memory = parts.Sum(part => part.Memory),
                Hung = parts.Count(part => part.Hung),
                Processes = parts.Select(part => part.Key).ToList(),
                Parts = parts,
            }).WithGpu(parts));
        }
        return mine;
    }
}
