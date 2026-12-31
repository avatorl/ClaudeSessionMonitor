// Asks Claude Code whether its MCP servers can be reached, with the command "claude mcp list". Claude Code then connects to each of
// them for a moment, which can also start servers on this PC, so this happens only when the user clicks "Check connections". No
// question is sent to Claude and no tokens are used.
using System.Text.RegularExpressions;

namespace VitalSignsStrip.Core;

public static class McpCheck
{
    // Asks for the servers of a session in this folder. The answer names, for each server, what is wrong with it, or has an empty text
    // if it is connected. Nothing if Claude Code did not answer. One server alone may take 30 seconds before Claude Code gives up.
    public static async Task<IReadOnlyDictionary<string, string>?> AskAsync(string folder) =>
        await ClaudePlugins.RunAsync(folder, TimeSpan.FromSeconds(90), "mcp", "list") is { } answer ? Read(answer) : null;

    // Reads that answer. A line has the form "name: address or command - ✔ Connected". The address is passed over.
    public static IReadOnlyDictionary<string, string> Read(string answer)
    {
        var found = new Dictionary<string, string>();
        foreach (Match line in Regex.Matches(answer, @"^(?<name>.+?): .*- (?<sign>[^\w\s]) (?<words>.+?)\s*$", RegexOptions.Multiline))
        {
            string words = line.Groups["words"].Value;
            bool Says(string text) => words.StartsWith(text, StringComparison.OrdinalIgnoreCase);
            string? problem = Says("Connected") ? ""
                : Says("Needs authentication") ? SignIn
                : Says("Not checked") ? "was not checked, because Claude Code does not trust this folder yet. Open a session in it once"
                : Says("Blocked") ? "is blocked by your organization"
                // Off, or not approved yet: the list says that already.
                : Says("Disabled") || Says("Pending") || Says("Rejected") ? null
                : "does not connect" + Because(words);
            if (problem != null) found[line.Groups["name"].Value] = problem;
        }
        return found;
    }

    public const string SignIn = "needs you to sign in: type /mcp in a session";

    // The reason for a failed connection in plain words, from Claude Code's own word for it, or an empty text if it is an unknown one.
    public static string Because(string code)
    {
        bool Has(params string[] words) => words.Any(w => code.Contains(w, StringComparison.OrdinalIgnoreCase));
        return Has("TIMEOUT", "timed out") ? ": no answer"
            : Has("ENOENT", "not found", "not recognized") ? ": its program or address was not found"
            : Has("AUTH", "401", "403") ? ": the sign-in was refused"
            : Has("CONNECTION_CLOSED") ? ": it ended right after its start"
            : Has("REFUSED", "ENOTFOUND", "network", "fetch failed") ? ": it could not be reached" : "";
    }
}
