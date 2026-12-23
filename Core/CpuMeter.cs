// Measures how busy the whole PC's processor is, as a percentage.
using System.Runtime.InteropServices;

namespace ClaudeSessionMonitor.Core;

// Windows only counts how long the processor has been idle and running in total since the PC started. The percentage
// comes from comparing two readings, so it is the average over the time between them.
// "read" returns those two counters; tests replace it with made-up numbers.
public sealed class CpuMeter(Func<(long Idle, long Total)?> read)
{
    // The previous reading.
    private (long Idle, long Total)? _last;

    // The normal meter, which asks Windows.
    public CpuMeter() : this(ReadWindowsCounters) { }

    // Returns the processor use since the previous call, from 0 to 100. Returns nothing the first time, because there
    // is no earlier reading to compare with.
    public int? Measure()
    {
        var before = _last;
        _last = read();
        if (before is not { } a || _last is not { } b || b.Total <= a.Total) return null;
        double busy = 1 - (double)(b.Idle - a.Idle) / (b.Total - a.Total);
        return (int)Math.Round(Math.Clamp(busy, 0, 1) * 100);
    }

    // Forgets the previous reading. Used when measuring pauses, so that the next value does not cover the pause.
    public void Reset() => _last = null;

    // Asks Windows for the time all processor cores together have spent idle, on system work and on programs.
    private static (long, long)? ReadWindowsCounters() =>
        // What Windows calls "kernel" time already includes the idle time.
        GetSystemTimes(out long idle, out long kernel, out long user) ? (idle, kernel + user) : null;

    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
}
