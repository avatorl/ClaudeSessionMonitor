// Asks Claude Code itself about its plugins, with the commands "claude plugin list" and "claude plugin details". Only it knows
// the plugins that are built in, problems while loading, and how many tokens a plugin adds to every session. No question is sent
// to Claude and no tokens are used. This happens only while the user looks at the plugins, and the answers are remembered until
// the app ends.
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ClaudeSessionMonitor.Core;

// One plugin of Claude Code's own list. "Entry" is all that the list says about it, for those plugins that have files.
public sealed record ToldPlugin(string Id, string Title, string Summary, string Category, bool OnByDefault, IReadOnlyList<string> Errors, JsonElement Entry = default);

public static class ClaudePlugins
{
    private static readonly ConcurrentDictionary<string, string> Costs = new();

    // Claude Code's list of its plugins, or nothing if it can't be asked.
    public static async Task<IReadOnlyList<ToldPlugin>?> ListAsync() => await AskAsync("list", "--json") is { } answer ? List(answer) : null;

    public static IReadOnlyList<ToldPlugin>? List(string answer)
    {
        try
        {
            using var list = JsonDocument.Parse(answer);
            if (list.RootElement.ValueKind != JsonValueKind.Array) return null;
            return list.RootElement.EnumerateArray().Where(p => p.Text("id") != "").Select(p => new ToldPlugin(p.Text("id"), p.Text("displayName"),
                SkillReader.OneLine(SkillReader.FirstOf(p.Text("summary"), p.Text("description"))), p.Text("category"),
                SkillReader.Field(p, "defaultEnabled").ValueKind != JsonValueKind.False, SkillReader.Texts(SkillReader.Field(p, "errors")), p.Clone())).ToList();
        }
        catch (JsonException) { return null; }
    }

    // How many tokens a plugin adds to every session, as Claude Code estimates it, such as "~850". Nothing if not asked yet,
    // and an empty text if Claude Code did not say.
    public static string? Cost(Skill plugin) => Costs.GetValueOrDefault($"{plugin.Id} {plugin.Version}");

    // Asks for the estimate of those plugins that have files and whose answer is not known yet, a few at a time. "Go on" is looked at before each.
    // Returns whether anything new was learned.
    public static async Task<bool> LearnCostsAsync(IEnumerable<Skill> plugins, Func<bool> goOn)
    {
        var open = plugins.Where(p => (p.Version != "" || p.File != null) && Cost(p) == null).ToList();
        await Parallel.ForEachAsync(open, new ParallelOptions { MaxDegreeOfParallelism = 3 }, async (plugin, _) =>
        {
            if (goOn() && await AskAsync("details", plugin.Id) is { } answer) Costs[$"{plugin.Id} {plugin.Version}"] = CostIn(answer);
        });
        return open.Any(p => Cost(p) != null);
    }

    public static string CostIn(string answer) => Regex.Match(answer, @"Always-on:\s*~?\s*([\d.,]+k?)\s*tok") is { Success: true } m ? $"~{m.Groups[1].Value}" : "";

    // Runs one "claude plugin" command that only reads, and returns its answer, or nothing if that failed.
    private static async Task<string?> AskAsync(params string[] words)
    {
        if (SessionStarter.FindProgram("claude.exe") is not { } claude) return null;
        var start = new ProcessStartInfo(claude)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath(),
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8,
        };
        start.ArgumentList.Add("plugin");
        foreach (string word in words) start.ArgumentList.Add(word);
        SessionStarter.RemoveClaudeVariables(start.Environment);
        try
        {
            using var process = Process.Start(start);
            if (process == null) return null;
            // If the app is closed meanwhile, this program must not go on without it.
            Helpers.Add(process);
            process.StandardInput.Close();
            var answer = process.StandardOutput.ReadToEndAsync();
            var complaint = process.StandardError.ReadToEndAsync();
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try { await process.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException)
            {
                // WARNING: ends a program. It is only the one started above, which has had 30 seconds for a small answer.
                Helpers.Stop(process);
                return null;
            }
            await complaint;
            return process.ExitCode == 0 ? await answer : null;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException) { return null; }
    }
}
