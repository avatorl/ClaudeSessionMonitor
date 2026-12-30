// Asks a helper program a question, and makes sure that no helper this app started outlives it, also if the app crashes or
// is ended by force.
// WARNING: only for helpers that answer one question and end, such as "claude -p". Never add a Claude session of the user:
// those must go on without this app, and stopping one that is still starting does lasting harm (see CLAUDE.md).
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace VitalSignsStrip.Core;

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

    // Starts a helper, hands it a question and returns what it wrote, what it complained about and its exit code. Its input and
    // both outputs must be redirected. The limit covers every step: a helper can hang before it has read the question, and a
    // program that it left behind can keep its output open after its end. Then this fails with a TimeoutException.
    public static async Task<(string Answer, string Complaint, int ExitCode)> AskAsync(ProcessStartInfo start, string question, TimeSpan limit)
    {
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Claude Code could not be started.");
        // If the app is closed meanwhile, the helper must not go on without it.
        Add(process);
        var talk = TalkAsync(process, question);
        try { return await talk.WaitAsync(limit); }
        catch (TimeoutException)
        {
            // WARNING: ends a program. It is only the one started above, with what it started itself. It has had its time.
            Stop(process);
            // What was still being written or read fails now, or later without anyone waiting for it. That is expected, so it
            // must not be noted as an error of the app.
            _ = talk.ContinueWith(ended => ended.Exception, TaskContinuationOptions.OnlyOnFaulted);
            throw;
        }
    }

    // The steps of AskAsync that can take for ever.
    private static async Task<(string, string, int)> TalkAsync(Process process, string question)
    {
        // Both outputs are read from the start, because a helper stops when one of them is full.
        var answer = process.StandardOutput.ReadToEndAsync();
        var complaint = process.StandardError.ReadToEndAsync();
        try
        {
            await process.StandardInput.WriteAsync(question);
            process.StandardInput.Close();
        }
        // It ended before it read the question. Why, is in what it wrote.
        catch (IOException) { }
        await process.WaitForExitAsync();
        return (await answer, await complaint, process.ExitCode);
    }

    // Makes the group, and tells Windows to end its members when the group is gone.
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
