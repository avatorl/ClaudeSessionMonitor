// Measures the use of the graphics processor (GPU) and its memory, for the whole PC and for each process, from Windows' own
// performance counters. Nothing is opened before the first look, and Dispose closes everything again.
using System.Runtime.InteropServices;

namespace VitalSignsStrip.Core;

// The use of the whole PC. "OwnMemory" says whether the memory is that of a graphics card; otherwise it is normal RAM,
// which graphics built into the processor borrow. The total is 0 if Windows does not tell it.
public sealed record GpuTotals(double Percent, long Memory, long MemoryTotal, bool OwnMemory)
{
    public int? MemoryPercent => MemoryTotal > 0 ? (int)Math.Round(Math.Min(100, Memory * 100.0 / MemoryTotal)) : null;
}

// What one process uses: the percentage of each part of the GPU, and bytes of memory. The memory is empty if Windows tells
// an impossible amount.
public sealed record GpuShare(IReadOnlyDictionary<string, double> Engines, long? Memory)
{
    public static readonly GpuShare None = new(new Dictionary<string, double>(), 0);
}

public sealed class GpuMeter : IDisposable
{
    // Windows' counters. Closed again if this PC doesn't have all of them.
    private readonly WindowsCounters _counters = new();
    private IntPtr _use, _memory, _allMemory;
    private bool _opened;
    // The use is measured between two looks, so the first one gives no result.
    private bool _started;

    public bool Started => _started;

    // Notes the counters as they are now, without a result.
    public void Start()
    {
        Open();
        if (_counters.IsOpen) _started = _counters.Collect();
    }

    // The use since the previous look: the whole PC, and each process that has anything to do with the GPU, by its number.
    // Empty (null) at the first look and on a PC without these counters.
    public (GpuTotals Totals, Dictionary<long, GpuShare> Processes)? Read()
    {
        bool first = !_started;
        Start();
        if (first || !_started) return null;

        // A GPU has several parts ("engines") that work side by side, such as for 3D and for video. Windows counts each
        // one for each process.
        var engines = new Dictionary<long, Dictionary<string, double>>();
        foreach (var (name, value) in WindowsCounters.Values(_use))
        {
            if (value <= 0 || Split(name) is not var (id, engine)) continue;
            if (!engines.TryGetValue(id, out var own)) engines[id] = own = [];
            own[engine] = own.GetValueOrDefault(engine) + value;
        }
        var memory = new Dictionary<long, double>();
        foreach (var (name, value) in WindowsCounters.Values(_memory))
            if (Split(name) is var (id, _)) memory[id] = memory.GetValueOrDefault(id) + value;

        var (total, isOwn) = Capacity.Value;
        var processes = engines.Keys.Union(memory.Keys).ToDictionary(id => id,
            id => new GpuShare(engines.TryGetValue(id, out var own) ? own : GpuShare.None.Engines, Possible(memory.GetValueOrDefault(id), total)));
        // The memory of the whole PC has its own counter: programs share much of it, so their sum would be too high.
        return (new(Busiest(processes.Values) ?? 0, (long)WindowsCounters.Values(_allMemory).Sum(one => one.Value), total, isOwn), processes);
    }

    // The counter for the memory of one process. A graphics card is judged by its own memory ("Dedicated Usage"). Built-in
    // graphics have next to none, so there it is the normal RAM they use now ("Local Usage"). The obvious counter for that,
    // "Shared Usage", must not be used: for some programs it only ever grows. It was seen at 232 GB for OBS, which really
    // used 178 MB, on a PC with 32 GB (30 December 2026).
    public static string ProcessCounter(bool ownMemory) => ownMemory ? "Dedicated Usage" : "Local Usage";

    // The memory of one process, or empty if it can't be true, because it is more than there is: Windows' counters for single
    // processes are known to go wrong. Without a known total (0), only a negative amount is impossible.
    public static long? Possible(double memory, long total) => memory >= 0 && (total <= 0 || memory <= total) ? (long)memory : null;

    // The use of the GPU by some processes together, as Task Manager counts it: that of the part that is busiest. Adding
    // up different parts would give more than 100%. Empty if nothing is known.
    public static double? Busiest(IEnumerable<GpuShare?> shares)
    {
        bool known = false;
        var sums = new Dictionary<string, double>();
        foreach (var share in shares)
        {
            if (share == null) continue;
            known = true;
            foreach (var (engine, use) in share.Engines) sums[engine] = sums.GetValueOrDefault(engine) + use;
        }
        return !known ? null : sums.Count == 0 ? 0 : Math.Min(100, sums.Values.Max());
    }

    // Windows names each counter like "pid_1964_luid_0x0_0x20A53_phys_0_eng_0_engtype_3D": the process, then the part.
    public static (long Id, string Engine)? Split(string name)
    {
        if (!name.StartsWith("pid_", StringComparison.OrdinalIgnoreCase)) return null;
        int end = name.IndexOf('_', 4);
        return end > 0 && long.TryParse(name.AsSpan(4, end - 4), out long id) ? (id, name[(end + 1)..]) : null;
    }

    // Asks Windows to prepare the counters. The stars stand for all processes, also ones that start later. Reading all of
    // them was measured at under 1 ms; only a few would hardly be faster and could miss one that begins to use the GPU.
    private void Open()
    {
        if (_opened) return;
        _opened = true;
        if (!_counters.Open()) return;
        // For the whole PC, "Shared Usage" is right; only for single processes it goes wrong (see ProcessCounter).
        bool own = Capacity.Value.Own;
        string whole = own ? "Dedicated Usage" : "Shared Usage";
        _use = _counters.Add(@"\GPU Engine(*)\Utilization Percentage");
        _memory = _counters.Add(@"\GPU Process Memory(*)\" + ProcessCounter(own));
        _allMemory = _counters.Add(@"\GPU Adapter Memory(*)\" + whole);
        if (_use == IntPtr.Zero || _memory == IntPtr.Zero || _allMemory == IntPtr.Zero)
            Close();
    }

    // How much memory the GPU has, asked once because it does not change: that of the graphics cards, or if there is none,
    // the RAM that built-in graphics may borrow.
    private static readonly Lazy<(long Total, bool Own)> Capacity = new(() =>
    {
        long own = 0, shared = 0;
        var id = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        if (CreateDXGIFactory1(ref id, out IntPtr factory) != 0) return (0, false);
        IntPtr buffer = Marshal.AllocHGlobal(312);
        try
        {
            // Windows offers these functions as numbered places in a table: 12 gives the next adapter, 10 describes it.
            for (int i = 0; i < 16 && Function<EnumAdapters>(factory, 12)(factory, i, out IntPtr adapter) == 0; i++)
            {
                // Mark 2 means an adapter that only exists as software; it has no memory.
                if (Function<Describe>(adapter, 10)(adapter, buffer) == 0 && (Marshal.ReadInt32(buffer, 304) & 2) == 0)
                {
                    own += Marshal.ReadInt64(buffer, 272);
                    shared = Math.Max(shared, Marshal.ReadInt64(buffer, 288));
                }
                Marshal.Release(adapter);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            Marshal.Release(factory);
        }
        // Built-in graphics often have a small fixed piece, usually 128 MB, which says nothing about their use.
        return own > 512L << 20 ? (own, true) : (shared, false);
    });

    // One of the functions that a Windows object offers, by its place in the object's own list.
    private static T Function<T>(IntPtr thing, int place) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(thing), place * IntPtr.Size));

    // Ends the measuring and gives back what Windows set aside for it.
    private void Close()
    {
        _counters.Dispose();
        _started = false;
    }

    public void Dispose() => Close();

    // Declarations of the Windows functions used above.
    private delegate int EnumAdapters(IntPtr factory, int number, out IntPtr adapter);
    private delegate int Describe(IntPtr adapter, IntPtr description);
    [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(ref Guid kind, out IntPtr factory);
}
