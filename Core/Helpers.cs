// Makes sure that a helper program this app started never outlives it, also if the app crashes or is ended by force.
// WARNING: only for helpers that answer one question and end, such as "claude -p". Never add a Claude session of the user:
// those must go on without this app, and stopping one that is still starting does lasting harm (see CLAUDE.md).
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ClaudeSessionMonitor.Core;

public static class Helpers
{
    // A group of programs that Windows ends together when this app is gone, because then nobody holds the group any more.
    // Programs that a helper starts belong to it too.
    private static readonly SafeFileHandle Group = MakeGroup();

    // Puts a program that was just started into the group. If Windows refuses, the program simply runs on as before.
    public static void Add(Process helper) => AssignProcessToJobObject(Group, helper.Handle);

    // WARNING: ends a helper and what it started, and nothing else. Does nothing if it has ended by itself.
    public static void Stop(Process helper)
    {
        try { if (!helper.HasExited) helper.Kill(entireProcessTree: true); }
        // It ended at this very moment, or part of it could not be stopped.
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { }
    }

    private static SafeFileHandle MakeGroup()
    {
        var group = CreateJobObject(IntPtr.Zero, null);
        var limits = new Limits { Flags = 0x2000 /* end all members when the group is gone */ };
        SetInformationJobObject(group, 9 /* this kind of limits */, ref limits, Marshal.SizeOf<Limits>());
        return group;
    }

    // Windows' form for the limits of a group. Only the flags are used.
    [StructLayout(LayoutKind.Sequential)]
    private struct Limits
    {
        public long ProcessTime, GroupTime;
        public uint Flags;
        public nuint SmallestMemory, LargestMemory;
        public uint MostProcesses;
        public nuint Processors;
        public uint Priority, Scheduling;
        public ulong Reads, Writes, Others, BytesRead, BytesWritten, BytesOther;
        public nuint ProcessMemory, GroupMemory, MostProcessMemory, MostGroupMemory;
    }
    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode)] private static extern SafeFileHandle CreateJobObject(IntPtr security, string? name);
    [DllImport("kernel32.dll")] private static extern bool SetInformationJobObject(SafeFileHandle group, int kind, ref Limits limits, int size);
    [DllImport("kernel32.dll")] private static extern bool AssignProcessToJobObject(SafeFileHandle group, IntPtr process);
}
