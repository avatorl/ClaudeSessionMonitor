// Reads Windows' own performance counters, the same ones that Performance Monitor shows. Used for the graphics processor
// (GpuMeter) and for the speed of the processor (CpuSpeedMeter). Nothing is opened before "Open", and Dispose gives everything back.
using System.Runtime.InteropServices;

namespace VitalSignsStrip.Core;

public sealed class WindowsCounters : IDisposable
{
    // Windows' question, to which counters are added. Zero while closed, or if Windows refuses it.
    private IntPtr _query;

    public bool IsOpen => _query != IntPtr.Zero;

    // Prepares an empty question. Returns whether Windows accepted it.
    public bool Open()
    {
        if (!IsOpen && PdhOpenQuery(null, IntPtr.Zero, out _query) != 0) _query = IntPtr.Zero;
        return IsOpen;
    }

    // Adds a counter by its English name, which works in every language of Windows. A star in it stands for all its instances,
    // also those that appear later. The result is zero if this PC has no such counter.
    public IntPtr Add(string path) => IsOpen && PdhAddEnglishCounter(_query, path, IntPtr.Zero, out IntPtr counter) == 0 ? counter : IntPtr.Zero;

    // Notes all counters as they are now. Most values are averages between two such looks.
    public bool Collect() => IsOpen && PdhCollectQueryData(_query) == 0;

    // All values of one counter with the names of its instances. Those without a valid value are left out, such as a process
    // that has just started or ended.
    public static List<(string Name, double Value)> Values(IntPtr counter)
    {
        var found = new List<(string, double)>();
        if (counter == IntPtr.Zero) return found;
        const int format = 0x200 /* with decimals */ | 0x8000 /* also above 100 */;
        // The first call only tells how much room the answer needs.
        int size = 0;
        if (PdhGetFormattedCounterArray(counter, format, ref size, out _, IntPtr.Zero) != unchecked((int)0x800007D2) || size <= 0) return found;
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (PdhGetFormattedCounterArray(counter, format, ref size, out int count, buffer) != 0) return found;
            // Each entry takes 24 bytes: where its name is, whether the value is valid (0 or 1), and the value.
            for (IntPtr entry = buffer; count > 0; count--, entry += 24)
                if (Marshal.ReadInt32(entry, 8) is 0 or 1 && Marshal.PtrToStringUni(Marshal.ReadIntPtr(entry)) is { } name)
                    found.Add((name, BitConverter.Int64BitsToDouble(Marshal.ReadInt64(entry, 16))));
        }
        finally { Marshal.FreeHGlobal(buffer); }
        return found;
    }

    // Gives back what Windows set aside for the question and its counters.
    public void Dispose()
    {
        if (IsOpen) _ = PdhCloseQuery(_query);
        _query = IntPtr.Zero;
    }

    // Declarations of the Windows functions used above.
    [DllImport("pdh.dll", EntryPoint = "PdhOpenQueryW", CharSet = CharSet.Unicode)] private static extern int PdhOpenQuery(string? source, IntPtr data, out IntPtr query);
    [DllImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", CharSet = CharSet.Unicode)] private static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr data, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW")] private static extern int PdhGetFormattedCounterArray(IntPtr counter, int format, ref int size, out int count, IntPtr buffer);
    [DllImport("pdh.dll")] private static extern int PdhCloseQuery(IntPtr query);
}
