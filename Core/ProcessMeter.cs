// Lists the programs that use much of the processor or memory, for the process list.
using System.Runtime.InteropServices;

namespace ClaudeSessionMonitor.Core;

// One process: its number, and when it started. Numbers are reused, so both are needed to mean the same process later.
public readonly record struct ProcessKey(long Id, long Started);

// All processes of one program together. The processor use is empty while it is not known yet. "Hung" counts
// those with a window that does not respond. The line for all the small ones has no list of processes.
public sealed record ProcessUse(string Name, int Count, double? Cpu, long? Memory, int Hung, IReadOnlyList<ProcessKey> Processes, bool Listed = true)
{
    // The same processes one by one, for a program that is expanded in the list.
    public IReadOnlyList<ProcessPart> Parts { get; init; } = [];
    // Only for the line of one process within its program: what the line says instead of the program's name.
    public string? Label { get; init; }
    // The one line for all the small processes within an expanded program.
    public bool Combined { get; init; }
    // The use of the graphics processor in percent and of its memory in bytes; empty if it is not read or not known.
    public double? Gpu { get; init; }
    public long? GpuMemory { get; init; }

    // The same line with the graphics use of these processes together.
    public ProcessUse WithGpu(IEnumerable<ProcessPart> parts)
    {
        var shares = parts.Select(part => part.Gpu).OfType<GpuShare>().ToList();
        return shares.Count == 0 ? this : this with { Gpu = GpuMeter.Busiest(shares), GpuMemory = shares.Sum(share => share.Memory) };
    }
}

// One process of a program, with its own share of the processor and memory.
public sealed record ProcessPart(ProcessKey Key, double? Cpu, long Memory, bool Hung)
{
    // The running processes behind it, the one that started it directly first.
    public IReadOnlyList<Starter> Starters { get; init; } = [];
    // Its use of the graphics processor; empty if that is not read or not known yet.
    public GpuShare? Gpu { get; init; }
}

public sealed class ProcessMeter : IDisposable
{
    // The name of the line for all the small ones together.
    public const string Others = "All other processes";
    // A program is listed above either of these: percent of the whole processor, or bytes of memory.
    // The user can change both in the settings.
    public static double LeastCpu { get; set; } = 1;
    public static long LeastMemory { get; set; } = 100L * 1024 * 1024;
    // Below these limits, so next to nothing. Values that are not known yet don't count as small. If the graphics
    // processor is read, the limit for the processor counts for it too.
    public static bool IsSmall(double? cpu, long? memory, double? gpu = null) => cpu < LeastCpu && memory < LeastMemory && !(gpu >= LeastCpu);
    // Whether the use of the graphics processor is read, too (a setting). While it is not, nothing is opened for it.
    public static bool ReadGpu { get; set; }
    private GpuMeter? _gpu;
    // The graphics use of the whole PC at the latest result; empty if it is not read or not known yet.
    public GpuTotals? Gpu { get; private set; }
    // A program stays listed this long after it dropped below both, so that rows don't come and go all the time.
    private static readonly TimeSpan Linger = TimeSpan.FromSeconds(5);

    // Processor time used so far by each process, at the last look.
    private Dictionary<(long Id, long Started), long> _times = [];
    private readonly Dictionary<string, DateTime> _lastAbove = new(StringComparer.OrdinalIgnoreCase);
    private long _lookedAt;
    // For averaging the memory between two results: the sum of the looks in between, and how many there were.
    private readonly Dictionary<string, long> _memorySum = new(StringComparer.OrdinalIgnoreCase);
    private int _samples;
    // The same for each single process, with the number of looks it was there.
    private readonly Dictionary<ProcessKey, (long Sum, int Count)> _partMemory = [];
    // The window can ask to forget while a look runs elsewhere; this keeps the two apart.
    private readonly Lock _busy = new();
    // The room Windows writes its answer into. Kept between looks and made larger when needed.
    private IntPtr _buffer;
    private int _size = 512 * 1024;

    // Every process there was at the latest look, also one that gave no result. Replaced as a whole at each look.
    public IReadOnlySet<ProcessKey> Alive { get; private set; } = new HashSet<ProcessKey>();

    // Forgets the last look, so that the next one does not average over the time in between.
    public void Reset()
    {
        lock (_busy) Forget();
    }

    private void Forget()
    {
        _memorySum.Clear();
        _partMemory.Clear();
        _samples = 0;
        _times.Clear();
        _lastAbove.Clear();
        _lookedAt = 0;
        CloseGpu();
    }

    private void CloseGpu()
    {
        _gpu?.Dispose();
        (_gpu, Gpu) = (null, null);
    }

    // Looks at all processes once. A result is given at most every "every" (zero: at every look); otherwise the look is only
    // noted and the answer is empty (null). The processor use is the average since the previous result, so the first has
    // none; the memory is the average of the looks since then.
    public List<ProcessUse>? Read(TimeSpan every)
    {
        lock (_busy) return Look(every);
    }

    private List<ProcessUse>? Look(TimeSpan every)
    {
        if (!Ask()) return [];
        long now = DateTime.UtcNow.Ticks;
        // A little early is fine: the looks don't come at exact seconds.
        // With a waiting time, the very first look only starts the measuring, so that every result is a full average.
        bool first = _lookedAt == 0;
        bool report = first ? every == TimeSpan.Zero : now - _lookedAt >= every.Ticks - TimeSpan.TicksPerSecond / 2;
        // The processor time all processors together had since the last look, in the same unit as the times below.
        double available = _lookedAt == 0 ? 0 : (double)(now - _lookedAt) * Environment.ProcessorCount;
        var times = new Dictionary<(long, long), long>();
        var programs = new Dictionary<string, (List<ProcessKey> Processes, long Time, long Memory, int Hung)>(StringComparer.OrdinalIgnoreCase);
        // Each process by itself: its program, the processor time it used since the last look, and its memory now.
        var single = new List<(string Name, ProcessKey Key, long Used, long Memory, bool Hung)>();
        var hung = HungProcesses();
        // Every process with the number of the one that started it.
        var all = new Dictionary<long, (string Name, long Started, long Starter)>();

        // Windows writes one entry per process; each says how far away the next one is. The numbers below are the places
        // of the values within an entry on 64-bit Windows, which is the only kind the app is made for.
        for (IntPtr entry = _buffer; ;)
        {
            long id = Marshal.ReadInt64(entry, 80);
            // Process 0 is not a program: its time is the time in which the processor had nothing to do.
            if (id != 0)
            {
                string name = Name(entry);
                long used = 0;
                // Process numbers are reused, so the start time tells an old process from a new one.
                // (The same two numbers as in ProcessKey.)
                var key = (id, Marshal.ReadInt64(entry, 32));
                long total = Marshal.ReadInt64(entry, 40) + Marshal.ReadInt64(entry, 48);
                times[key] = total;
                if (_times.TryGetValue(key, out long before)) used = total - before;
                // One that started since then has used all of its time within these seconds.
                else if (_lookedAt != 0 && key.Item2 > 0 && DateTime.FromFileTimeUtc(key.Item2).Ticks >= _lookedAt) used = total;
                // The memory only this process uses, as Task Manager shows it.
                long memory = Marshal.ReadInt64(entry, 8);
                if (!programs.TryGetValue(name, out var sum)) sum = (new(), 0, 0, 0);
                sum.Processes.Add(new(id, Marshal.ReadInt64(entry, 32)));
                all[id] = (name, key.Item2, Marshal.ReadInt64(entry, 88));
                single.Add((name, new(id, key.Item2), used, memory, hung.Contains(id)));
                programs[name] = (sum.Processes, sum.Time + used, sum.Memory + memory, sum.Hung + (hung.Contains(id) ? 1 : 0));
            }
            int next = Marshal.ReadInt32(entry);
            if (next == 0) break;
            entry += next;
        }
        Alive = programs.Values.SelectMany(p => p.Processes).ToHashSet();
        _samples++;
        if (!ReadGpu) CloseGpu();
        else _gpu ??= new();
        if (!report)
        {
            // Windows itself averages the graphics use between two looks, so in between nothing needs to be read.
            if (_gpu is { Started: false }) _gpu.Start();
            // Only the memory is added up. The processor times stay those of the last result, or of the first look.
            if (first) (_times, _lookedAt) = (times, now);
            foreach (var (name, sum) in programs) _memorySum[name] = _memorySum.GetValueOrDefault(name) + sum.Memory;
            foreach (var one in single)
            {
                var (memory, looks) = _partMemory.GetValueOrDefault(one.Key);
                _partMemory[one.Key] = (memory + one.Memory, looks + 1);
            }
            return null;
        }
        foreach (var (name, sum) in programs.ToList())
            programs[name] = sum with { Memory = (_memorySum.GetValueOrDefault(name) + sum.Memory) / _samples };
        // The graphics use since the last result, and the graphics memory as it is now.
        var gpu = _gpu?.Read();
        Gpu = gpu?.Totals;
        // A single process is averaged over the looks it was there, so that a new one doesn't seem smaller than it is.
        var parts = single.ToLookup(one => one.Name, one =>
        {
            var (memory, looks) = _partMemory.GetValueOrDefault(one.Key);
            return new ProcessPart(one.Key, available > 0 ? Math.Min(100, one.Used * 100 / available) : null,
                (memory + one.Memory) / (looks + 1), one.Hung) 
            {
                Starters = Starters.Behind(one.Key.Id, all),
                // A process that Windows does not name there does not use the GPU.
                Gpu = gpu is { } known ? known.Processes.GetValueOrDefault(one.Key.Id, GpuShare.None) : null,
            };
        }, StringComparer.OrdinalIgnoreCase);
        _memorySum.Clear();
        _partMemory.Clear();
        _samples = 0;
        _times = times;
        _lookedAt = now;

        var time = new DateTime(now, DateTimeKind.Utc);
        var shown = new List<ProcessUse>();
        foreach (var (name, sum) in programs)
        {
            double? cpu = available > 0 ? Math.Min(100, sum.Time * 100 / available) : null;
            long memory = sum.Memory;
            var own = parts[name].ToList();
            var use = new ProcessUse(name, sum.Processes.Count, cpu, memory, sum.Hung, sum.Processes) { Parts = own }.WithGpu(own);
            if (cpu > LeastCpu || memory > LeastMemory || use.Gpu > LeastCpu) _lastAbove[name] = time;
            // A program that does not respond is always listed, however little it uses.
            bool listed = sum.Hung > 0 || (_lastAbove.TryGetValue(name, out var above) && time - above <= Linger);
            shown.Add(use with { Listed = listed });
        }
        return shown;
    }

    // The processes with a window that has not reacted for about 5 seconds, which Windows calls "Not responding".
    // Programs without a window can't be told apart from ones that are just waiting, so they are never in here.
    private static HashSet<long> HungProcesses()
    {
        var hung = new HashSet<long>();
        // Windows calls this once for each window. Hidden windows are left out: nobody is waiting for those. So are
        // "cloaked" ones, such as those of Store apps that Windows has put to sleep.
        var kind = new char[8];
        EnumWindows((window, _) =>
        {
            // Over a frozen window, Windows' drawing program (dwm) lays a stand-in of the kind "Ghost". It must not count,
            // or dwm would look frozen as well.
            if (IsWindowVisible(window) && IsHungAppWindow(window) && new string(kind, 0, GetClassName(window, kind, kind.Length)) != "Ghost"
                && (DwmGetWindowAttribute(window, 14 /* cloaked */, out int cloaked, sizeof(int)) != 0 || cloaked == 0))
            {
                _ = GetWindowThreadProcessId(window, out int id);
                hung.Add(id);
            }
            return true;
        }, IntPtr.Zero);
        return hung;
    }

    // Asks Windows for all processes in one go. This needs no administrator rights, also for system processes.
    private bool Ask()
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (_buffer == IntPtr.Zero) _buffer = Marshal.AllocHGlobal(_size);
            int result = NtQuerySystemInformation(5 /* processes */, _buffer, _size, out int needed);
            if (result == 0) return true;
            // "Not enough room": get more than asked for, because new processes may have started meanwhile.
            if (result != unchecked((int)0xC0000004)) return false;
            Free();
            _size = Math.Max(needed, _size) + 64 * 1024;
        }
        return false;
    }

    // Entries in the process list that are part of Windows itself and have no program file, so no ".exe" belongs to them.
    private static readonly HashSet<string> NoFile = new(StringComparer.OrdinalIgnoreCase)
        { "System", "Idle", "Registry", "Secure System", "Memory Compression", "vmmem", "vmmemWSL" };

    // The file of a program in the list, such as "chrome.exe", or nothing for a part of Windows that has none.
    public static string? FileNameOf(string name) => NoFile.Contains(name) ? null : name + ".exe";

    // The program's file name, without ".exe".
    private static string Name(IntPtr entry)
    {
        int length = Marshal.ReadInt16(entry, 56) / 2;
        IntPtr text = Marshal.ReadIntPtr(entry, 64);
        if (length == 0 || text == IntPtr.Zero) return "System";
        string name = Marshal.PtrToStringUni(text, length);
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    private void Free()
    {
        if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
        _buffer = IntPtr.Zero;
    }

    public void Dispose()
    {
        CloseGpu();
        Free();
    }

    private delegate bool WindowFound(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowFound found, IntPtr data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, [Out] char[] name, int room);
    [DllImport("ntdll.dll")] private static extern int NtQuerySystemInformation(int what, IntPtr answer, int size, out int needed);
}
