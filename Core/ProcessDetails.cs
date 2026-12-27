// Says which file a process runs from, and what each process of an expanded program is, such as the graphics process or a
// tab of a browser. The latter comes from the command the process was started with. That command can hold private things, so only the kind is taken from it;
// the command itself is never shown or kept.
using System.Runtime.InteropServices;

namespace ClaudeSessionMonitor.Core;

public sealed class ProcessDetails
{
    // What was found out about each process. A process never changes its command, so it is asked only once.
    private readonly Dictionary<ProcessKey, string?> _kinds = [];

    // Forgets everything, when the process list closes.
    public void Clear() => _kinds.Clear();

    // The kind of a process, or nothing if its command doesn't tell or Windows doesn't allow reading it.
    public string? Kind(ProcessKey key)
    {
        if (!_kinds.TryGetValue(key, out string? kind)) _kinds[key] = kind = KindOf(CommandOf(key.Id));
        return kind;
    }

    // Reads the kind from a command. Browsers and the many programs built like Chrome (Edge, VS Code, Teams and others)
    // mark their helper processes with "--type=". The main process has no such mark.
    public static string? KindOf(string command)
    {
        string? type = ValueOf(command, "--type=");
        return type switch
        {
            null => null,
            "renderer" => command.Contains("--extension-process") ? "Extension" : "Tab or page",
            "gpu-process" => "Graphics",
            "crashpad-handler" => "Crash reporter",
            // A helper says which service it is, for example "network.mojom.NetworkService": the last part is its name.
            "utility" => ValueOf(command, "--utility-sub-type=") is { } service ? Spaced(service.Split('.')[^1]) : "Helper",
            _ => Spaced(type),
        };
    }

    // The text after a mark such as "--type=", up to the next space or quotation mark.
    private static string? ValueOf(string command, string mark)
    {
        int at = command.IndexOf(mark, StringComparison.Ordinal);
        if (at < 0) return null;
        string rest = command[(at + mark.Length)..];
        int end = rest.IndexOfAny([' ', '"']);
        string value = end < 0 ? rest : rest[..end];
        return value.Length > 0 ? value : null;
    }

    // Turns "NetworkService" or "crash-handler" into words: "Network service", "Crash handler".
    private static string Spaced(string name)
    {
        var words = new System.Text.StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            bool newWord = i > 0 && char.IsUpper(name[i]) && char.IsLower(name[i - 1]);
            if (newWord) words.Append(' ');
            char letter = name[i] is '-' or '_' ? ' ' : name[i];
            words.Append(i == 0 ? char.ToUpperInvariant(letter) : newWord ? char.ToLowerInvariant(letter) : letter);
        }
        return words.ToString();
    }

    // The file a process runs from, or nothing if Windows doesn't allow asking.
    public static string PathOf(long id)
    {
        const int basicFacts = 0x1000;
        IntPtr process = OpenProcess(basicFacts, false, (int)id);
        if (process == IntPtr.Zero) return "";
        var path = new char[1024];
        int length = path.Length;
        bool found = QueryFullProcessImageName(process, 0, path, ref length);
        CloseHandle(process);
        return found ? new string(path, 0, length) : "";
    }

    // Asks Windows for the command a process was started with. It only asks for the right to look at basic facts, which
    // is refused for processes of Windows and of administrators; then the answer is empty.
    private static string CommandOf(long id)
    {
        const int basicFacts = 0x1000, commandLine = 60;
        IntPtr process = OpenProcess(basicFacts, false, (int)id);
        if (process == IntPtr.Zero) return "";
        // Room for the longest command Windows allows (32,767 letters of 2 bytes) and the 16 bytes in front of it.
        const int room = 66 * 1024;
        IntPtr answer = Marshal.AllocHGlobal(room);
        try
        {
            if (NtQueryInformationProcess(process, commandLine, answer, room, out _) != 0) return "";
            // The answer starts with the length in bytes and, 8 bytes further, the place of the letters.
            IntPtr letters = Marshal.ReadIntPtr(answer, 8);
            return letters == IntPtr.Zero ? "" : Marshal.PtrToStringUni(letters, (ushort)Marshal.ReadInt16(answer) / 2);
        }
        finally
        {
            Marshal.FreeHGlobal(answer);
            CloseHandle(process);
        }
    }

    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(int rights, bool inherit, int id);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int form, [Out] char[] path, ref int length);
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(IntPtr process, int what, IntPtr answer, int size, out int needed);
}
