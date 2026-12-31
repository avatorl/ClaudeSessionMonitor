// Works out for each category of sessions on which days it was worked on, and how much was used on such a day on average. The
// timeline at the end of the Claude Usage view draws a strip for each of them.
namespace VitalSignsStrip.Core;

// Some days in a row, from the first to the last, counted from the first day of the period.
public readonly record struct DayRun(int From, int To)
{
    public int Length => To - From + 1;
}

// One category. "Runs" are the days with use, in their order: a new one begins after every day without use. "Missing" is what was
// used without a known price, in tokens.
public sealed record CategorySpan(string Name, int Sessions, IReadOnlyList<DayRun> Runs, Tokens Tokens, Tokens Missing)
{
    // The first and the last day with use, how many days that is, and on how many of these there was any use.
    public int From => Runs[0].From;
    public int To => Runs[^1].To;
    public int Length => To - From + 1;
    public int DaysUsed => Runs.Sum(r => r.Length);

    // The average of the days with use. If each run is drawn as high as this, their area together stands for everything used.
    public double PerDay => (double)Tokens.Total / DaysUsed;
}

public static class CategorySpans
{
    // Puts the sessions together by category, in the order in which work on the categories began; of those that began on the same
    // day, the one with the most use comes first. Sessions without a category share the name "none" and always stand last.
    // "missing" tells what some sessions used without a known price.
    public static List<CategorySpan> Of(IEnumerable<SessionUse> sessions, Func<string, string?> categoryOf, string none, Func<IReadOnlyList<SessionUse>, Tokens> missing) =>
        sessions.Where(s => s.Days.Count > 0).GroupBy(s => categoryOf(s.Id) ?? none).Select(g =>
            {
                var all = g.ToList();
                return new CategorySpan(g.Key, all.Count, RunsOf(all.SelectMany(s => s.Days)), all.Aggregate(new Tokens(), (sum, s) => sum + s.Tokens), missing(all));
            })
            // Nothing of the chosen kinds of tokens was used: there is nothing to draw.
            .Where(c => c.Tokens.Total > 0 || c.Missing.Total > 0)
            .OrderBy(c => c.Name == none).ThenBy(c => c.From).ThenByDescending(c => c.Tokens.Total).ToList();

    // Only the biggest: as many as together make up at least this share of everything used, such as 0.8, but never more than
    // "most". They stay in their order.
    public static List<CategorySpan> Biggest(IReadOnlyList<CategorySpan> all, double share, int most)
    {
        double enough = all.Sum(c => c.Tokens.Total) * share, sum = 0;
        var chosen = new HashSet<CategorySpan>(ReferenceEqualityComparer.Instance);
        foreach (var one in all.OrderByDescending(c => c.Tokens.Total))
        {
            // Without anything that has a known amount, the share means nothing, and only the number counts.
            if (chosen.Count == most || enough > 0 && sum >= enough) break;
            chosen.Add(one);
            sum += one.Tokens.Total;
        }
        return all.Where(chosen.Contains).ToList();
    }

    // Puts days that follow each other together. Days can be named more than once and in any order.
    private static List<DayRun> RunsOf(IEnumerable<int> days)
    {
        var runs = new List<DayRun>();
        foreach (int day in days.Distinct().Order())
            if (runs.Count > 0 && runs[^1].To == day - 1) runs[^1] = runs[^1] with { To = day };
            else runs.Add(new(day, day));
        return runs;
    }
}
