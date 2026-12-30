// Works out what started a program in the process list: a Claude session if there is one behind it, otherwise the program
// that started it directly.
namespace VitalSignsStrip.Core;

// A process that is still running and that stands behind another one, as the one that started it.
public sealed record Starter(long Id, string Name);

public static class Starters
{
    // The processes behind one process, the direct starter first, then that one's own starter and so on. "all" holds every
    // running process with its name, start time and the number of its starter.
    // Windows keeps the number of a starter that has ended, and gives such numbers to new processes. So a process only
    // counts as starter if it is older than the one it started; the chain ends there otherwise.
    public static List<Starter> Behind(long id, IReadOnlyDictionary<long, (string Name, long Started, long Starter)> all)
    {
        var chain = new List<Starter>();
        // Deeper chains don't occur in practice; the limit only makes sure that this always ends.
        while (chain.Count < 32 && all.TryGetValue(id, out var one) && one.Starter != id
            && all.TryGetValue(one.Starter, out var starter) && starter.Started <= one.Started)
        {
            chain.Add(new(one.Starter, starter.Name));
            id = one.Starter;
        }
        return chain;
    }

    // The word that every starter begins with that is Claude: a session ("Claude: Add search") or the program itself.
    public const string Claude = "Claude";

    // Whether this starter, as "Of" names it, is Claude.
    public static bool IsClaude(string? starter) => starter != null && starter.StartsWith(Claude, StringComparison.OrdinalIgnoreCase)
        && (starter.Length == Claude.Length || !char.IsLetterOrDigit(starter[Claude.Length]));

    // What started a program: Claude first, so that it is never hidden behind others, then the most frequent. "sessions" holds the names of the Claude sessions by process number;
    // "shown" turns a program's file name into the name the user knows. Processes that the program started itself are left
    // out, and so are those whose starter has ended. The list is empty if nothing is left.
    public static List<string> Of(string program, IEnumerable<ProcessPart> parts, IReadOnlyDictionary<long, string> sessions, Func<string, string> shown) =>
        parts.Select(part =>
            {
                // A session often starts a program through a shell, so the whole chain is searched for one.
                if (part.Starters.FirstOrDefault(s => sessions.ContainsKey(s.Id)) is { } session) return $"{Claude}: {sessions[session.Id]}";
                return part.Starters.FirstOrDefault() is { } direct && !direct.Name.Equals(program, StringComparison.OrdinalIgnoreCase) ? shown(direct.Name) : null;
            })
            .OfType<string>().GroupBy(name => name).OrderByDescending(group => IsClaude(group.Key)).ThenByDescending(group => group.Count()).ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.Key).ToList();
}
