// One line of the process list, as the window shows it. A line stays in its place and takes the values of whichever
// program belongs there now: moving lines about made every new result slow.
using System.ComponentModel;
using ClaudeSessionMonitor.Core;

namespace ClaudeSessionMonitor;

public sealed class ProcessRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title { get; private set; } = "";
    // The title again, with the file's name below it where the title shows the program's full name.
    public string Tip { get; private set; } = "";
    public string Cpu { get; private set; } = "";
    public string Memory { get; private set; } = "";
    // The lengths of the processor and memory bars, in the units of MainWindow.xaml.
    public double Bar { get; private set; }
    public double MemoryBar { get; private set; }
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

    // "fullBar" is the processor use in percent, and "fullMemory" the number of bytes, at which a bar has its full length.
    public void Show(ProcessUse use, double fullBar, double fullMemory, bool open = false, System.Windows.Media.ImageSource? icon = null, bool all = false, string? fullName = null)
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
        string tip = fullName != null && use.Label == null ? $"{title}\n{use.Name}.exe" : title;
        string cpu = use.Cpu is { } percent ? $"{percent:0.0}" : "–";
        string memory = use.Memory is { } bytes ? $"{bytes / (1024.0 * 1024):N0}" : "–";
        double bar = Math.Round(Longest * Math.Min(1, (use.Cpu ?? 0) / fullBar));
        double memoryBar = Math.Round(Longest * Math.Min(1, (use.Memory ?? 0) / fullMemory));
        bool hung = use.Hung > 0;
        // The line for the small processes together looks like any other process of the program.
        bool small = !use.Combined && ((use.Label != null || (all && use.Processes.Count > 0)) && ProcessMeter.IsSmall(use.Cpu, use.Memory));
        if (!looks && tip == Tip && (title, cpu, memory, bar, memoryBar, hung, small) == (Title, Cpu, Memory, Bar, MemoryBar, Hung, IsSmall)) return;
        Tip = tip;
        (Title, Cpu, Memory, Bar, MemoryBar, Hung, IsSmall) = (title, cpu, memory, bar, memoryBar, hung, small);
        PropertyChanged?.Invoke(this, new(null));
    }
}
