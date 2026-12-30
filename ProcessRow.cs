// One line of the process list, as the window shows it. A line stays in its place and takes the values of whichever
// program belongs there now: moving lines about made every new result slow.
using System.ComponentModel;
using VitalSignsStrip.Core;

namespace VitalSignsStrip;

public sealed class ProcessRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title { get; private set; } = "";
    // The name of the program's file, such as "chrome.exe"; nothing for the grey lines and for parts of Windows without one.
    public string? Tip { get; private set; }
    // The same for the column of file names, which a wide window has. The processes of an expanded program leave it empty,
    // because they all have the file of the line above.
    public string? File => IsPart ? null : Tip;
    // The tooltip of the name: what the columns would tell that the window has no room for, so the file, what started
    // the program, or both. Nothing while both columns are there.
    public string? NameTip { get; private set; }
    // What started the program, for the column that only a very wide window has, and the whole list for its tooltip.
    public string? StartedBy { get; private set; }
    public string? StartedByTip { get; private set; }
    // Whether that is Claude, and the text in two parts then, because the column highlights the word "Claude".
    public bool ByClaude => Starters.IsClaude(StartedBy);
    public string StartedByClaude => ByClaude ? StartedBy![..Starters.Claude.Length] : "";
    public string StartedByRest => ByClaude ? StartedBy![Starters.Claude.Length..] : StartedBy ?? "";
    public string Cpu { get; private set; } = "";
    public string Memory { get; private set; } = "";
    // What a screen reader says for the line.
    public string Spoken => $"{Title}, processor {Cpu} percent, memory {Memory} megabytes{(Gone ? ", closed" : "")}";
    // Windows' list gives this to screen readers as the name of the whole line.
    public override string ToString() => Spoken;
    // The lengths of the processor and memory bars, in the units of MainWindow.xaml.
    public double Bar { get; private set; }
    public double MemoryBar { get; private set; }
    // The same for the graphics processor and its memory; only seen while the user wants them shown.
    public string Gpu { get; private set; } = "";
    public string GpuMemory { get; private set; } = "";
    public double GpuBar { get; private set; }
    public double GpuMemoryBar { get; private set; }
    // Whether a window of this program does not respond; the name is red then and says "frozen".
    public bool Hung { get; private set; }
    // Whether all its processes have ended since the values were taken, which a paused or slow list can show.
    public bool Gone { get; private set; }
    // The newest values, for the menu that opens on a right click.
    public ProcessUse? Use { get; private set; }
    // A line that adds up what has no line of its own, drawn in grey: it has no processes that could be stopped.
    public bool IsRest => Use is { Processes.Count: 0, Combined: false };
    // The line for the small processes of a program together. It can't be clicked or stopped either.
    public bool IsCombined => Use is { Combined: true };
    // A line of one process within an expanded program, drawn further in.
    public bool IsPart => Use?.Label != null;
    // Uses little of both: under 1% of the processor and under 100 MB. Drawn fainter, for one process within a program
    // always, and for a whole program while all programs are listed.
    public bool IsSmall { get; private set; }
    // The arrow in front of a program that can be expanded; empty for all other lines.
    public string Arrow { get; private set; } = "";
    // The program's icon; only the line of a whole program has one.
    public System.Windows.Media.ImageSource? Icon { get; private set; }
    // A whole program without an icon of its own: the window draws an outlined one.
    public bool Plain => Icon == null && Use is { Label: null, Processes.Count: > 0 };

    // The length of a full bar.
    private const double Longest = 90;

    // How the list writes a percentage and a number of bytes, in its lines and in the total below them.
    public static string Percent(double? use, string unknown = "–") => use is { } percent ? $"{percent:0.0}" : unknown;
    public static string Megabytes(long? use, string unknown = "–") => use is { } bytes ? $"{bytes / (1024.0 * 1024):N0}" : unknown;

    // Fills in the newest values. The window only draws again if something visible changed.
    // Greys the line, or gives it its colours back. A line that is gone is no longer red.
    public void Check(IReadOnlySet<ProcessKey> alive)
    {
        bool gone = Use is { Processes.Count: > 0 } use && !use.Processes.Any(alive.Contains);
        if (gone == Gone) return;
        Gone = gone;
        if (gone) Hung = false;
        PropertyChanged?.Invoke(this, new(null));
    }

    // "fullBar" is the processor use in percent, and "fullMemory" the number of bytes, at which a bar has its full length;
    // the next two are the same for the graphics processor.
    public void Show(ProcessUse use, double fullBar, double fullMemory, double fullGpu, double fullGpuMemory, bool open = false, System.Windows.Media.ImageSource? icon = null, bool all = false, string? fullName = null, IReadOnlyList<string>? starters = null, bool fileShown = false, bool starterShown = false)
    {
        bool wasPart = IsPart;
        Use = use;
        // The arrow points right while closed and down while open (symbols of Windows' icon font).
        string arrow = use.Label == null && use.Count > 1 && use.Parts.Count > 0 ? (open ? "\uE70D" : "\uE76C") : "";
        bool looks = arrow != Arrow || wasPart != IsPart || icon != Icon;
        (Arrow, Icon) = (arrow, icon);
        // Newly taken values belong to processes that were just there.
        if (Gone)
        {
            Gone = false;
            PropertyChanged?.Invoke(this, new(null));
        }
        // The line for all the small programs together is simply called "SMALL PROCESSES".
        string name = use.Name == ProcessMeter.Others ? "SMALL PROCESSES" : fullName ?? use.Name;
        string title = use.Count > 1 ? $"{name}  ({use.Count})" : name;
        title = use.Label ?? title;
        if (use.Hung > 0) title += use.Count > 1 ? $"  ·  {use.Hung} frozen" : "  ·  frozen";
        // Only the file, because the line itself already shows the name. The grey lines have none.
        string? tip = use.Processes.Count > 0 ? ProcessMeter.FileNameOf(use.Name) : null;
        // The first one, and how many others there are. A tooltip only if the line can't show everything.
        string? startedBy = starters is { Count: > 0 } ? starters.Count > 1 ? $"{starters[0]}  +{starters.Count - 1}" : starters[0] : null;
        string? startedByTip = starters is { Count: > 1 } || startedBy?.Length > 25 ? string.Join("\n", starters!) : null;
        var hidden = new List<string>();
        if (!fileShown && tip != null) hidden.Add(tip);
        if (!starterShown && starters is { Count: > 0 })
            hidden.Add(starters.Count > 1 ? $"Started by:\n{string.Join("\n", starters)}" : $"Started by: {starters[0]}");
        string? nameTip = hidden.Count > 0 ? string.Join("\n", hidden) : null;
        string cpu = Percent(use.Cpu);
        string memory = Megabytes(use.Memory);
        double bar = Math.Round(Longest * Math.Min(1, (use.Cpu ?? 0) / fullBar));
        double memoryBar = Math.Round(Longest * Math.Min(1, (use.Memory ?? 0) / fullMemory));
        // Of the graphics use, nothing is known for the use not tied to a process, so that line stays empty there.
        string unknown = use.Processes.Count > 0 ? "–" : "";
        string gpu = Percent(use.Gpu, unknown);
        string gpuMemory = Megabytes(use.GpuMemory, unknown);
        double gpuBar = Math.Round(Longest * Math.Min(1, (use.Gpu ?? 0) / fullGpu));
        double gpuMemoryBar = Math.Round(Longest * Math.Min(1, (use.GpuMemory ?? 0) / fullGpuMemory));
        bool hung = use.Hung > 0;
        // The line for the small processes together looks like any other process of the program.
        bool small = !use.Combined && ((use.Label != null || (all && use.Processes.Count > 0)) && ProcessMeter.IsSmall(use.Cpu, use.Memory, use.Gpu));
        if (!looks && (gpu, gpuMemory, gpuBar, gpuMemoryBar) == (Gpu, GpuMemory, GpuBar, GpuMemoryBar) && (tip, nameTip, startedBy, startedByTip) == (Tip, NameTip, StartedBy, StartedByTip) && (title, cpu, memory, bar, memoryBar, hung, small) == (Title, Cpu, Memory, Bar, MemoryBar, Hung, IsSmall)) return;
        (Tip, NameTip, StartedBy, StartedByTip) = (tip, nameTip, startedBy, startedByTip);
        (Gpu, GpuMemory, GpuBar, GpuMemoryBar) = (gpu, gpuMemory, gpuBar, gpuMemoryBar);
        (Title, Cpu, Memory, Bar, MemoryBar, Hung, IsSmall) = (title, cpu, memory, bar, memoryBar, hung, small);
        PropertyChanged?.Invoke(this, new(null));
    }
}
