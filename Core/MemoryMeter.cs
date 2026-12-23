// Measures how full the whole PC's memory is, as a percentage.
using System.Runtime.InteropServices;

namespace ClaudeSessionMonitor.Core;

public static class MemoryMeter
{
    // Asks Windows how much of the PC's physical memory is in use, from 0 to 100. This is the percentage Task Manager shows.
    // Returns nothing if Windows gives no answer.
    public static int? Measure()
    {
        var status = new MemoryStatus { Size = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status) ? (int)status.PercentUsed : null;
    }

    // Windows' answer form (MEMORYSTATUSEX). Only the percentage is used, but all fields must be there.
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Size, PercentUsed;
        public ulong Total, Free, TotalPageFile, FreePageFile, TotalVirtual, FreeVirtual, FreeExtended;
    }
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
