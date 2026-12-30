// Reads a model's name ("claude-opus-5-6") as a family and a version, and works out from the days it was used when it
// was last or first used, and when one version gave way to the next.
namespace VitalSignsStrip.Core;

// One model: its family ("Opus"), its version (5, 6) and the name shown ("Opus 5.6"). A name of another form is its own
// family, without a version.
public sealed record ModelVersion(string Model, string Family, IReadOnlyList<int> Number, string Name)
{
    // Takes a model's name apart, such as "claude-opus-5-6".
    public static ModelVersion Of(string model)
    {
        var parts = model.Split('-');
        // A date at the end says which release it is, which is left out.
        var numbers = parts.Skip(2).TakeWhile(p => p.Length is > 0 and < 3 && p.All(char.IsAsciiDigit)).Select(int.Parse).ToList();
        if (parts[0] != "claude" || numbers.Count == 0 || parts[1].Length == 0)
        {
            string name = model == "" ? "Unknown model" : model;
            return new(model, name, [], name);
        }
        string family = char.ToUpperInvariant(parts[1][0]) + parts[1][1..];
        return new(model, family, numbers, $"{family} {string.Join('.', numbers)}");
    }

    // Below zero if this version is older than the other, above zero if newer. 5.10 is newer than 5.9, and 5.1 than 5.
    public int CompareNumber(ModelVersion other)
    {
        for (int i = 0; i < Math.Max(Number.Count, other.Number.Count); i++)
        {
            int difference = (i < Number.Count ? Number[i] : -1) - (i < other.Number.Count ? other.Number[i] : -1);
            if (difference != 0) return difference;
        }
        return 0;
    }
}

// A change from one version to the next. "Day" is counted from the first day shown and lies between two days, such as 12.5.
public sealed record VersionSwitch(string From, string To, double Day);

// Works out from the days of use how the models follow each other.
public static class ModelVersions
{
    // This many days without use, and a model counts as no longer used; and as new if it was not there for as long at
    // the start.
    public const int QuietDays = 3;

    // The first and last day with any use, counted from the first day shown, or null without use.
    public static (int First, int Last)? Used(ModelUse model)
    {
        int first = -1, last = -1;
        for (int day = 0; day < model.Days.Count; day++)
            if (model.Days[day].Total > 0) (first, last) = (first < 0 ? day : first, day);
        return first < 0 ? null : (first, last);
    }

    // What to add to a model's name: that it has not been used for some days, or that it is new. Empty for one in use
    // all along.
    public static string Remark(ModelUse model)
    {
        if (Used(model) is not var (first, last)) return "";
        int today = model.Days.Count - 1;
        if (today - last > QuietDays) return $"not used for {today - last} days";
        if (first < QuietDays) return "";
        int ago = today - first;
        return ago == 0 ? "first used today" : $"first used {ago} {(ago == 1 ? "day" : "days")} ago";
    }

    // The models that are the newest version of their family among those used.
    public static HashSet<string> Newest(IEnumerable<ModelUse> models) =>
        models.Where(m => Used(m) != null).Select(m => ModelVersion.Of(m.Model)).GroupBy(v => v.Family)
            .SelectMany(family => family.Where(v => family.All(other => v.CompareNumber(other) >= 0))).Select(v => v.Model).ToHashSet();

    // The moments when all older versions of a family stopped being used and a newer one was used instead. While both are
    // still in use, there is no such moment. If they were used side by side for a while, the older ones must have been
    // quiet for some days, because they may only be resting.
    public static List<VersionSwitch> Switches(IReadOnlyList<ModelUse> models)
    {
        var found = new List<VersionSwitch>();
        foreach (var family in models.Where(m => Used(m) != null).Select(m => (Use: m, Version: ModelVersion.Of(m.Model))).GroupBy(m => m.Version.Family))
            foreach (var newer in family)
            {
                var older = family.Where(m => m.Version.CompareNumber(newer.Version) < 0).ToList();
                if (older.Count == 0) continue;
                // The older version used last is the one that was replaced.
                var before = older.OrderBy(m => Used(m.Use)!.Value.Last).ThenBy(m => m.Version, Comparer<ModelVersion>.Create((a, b) => a.CompareNumber(b))).Last();
                int end = Used(before.Use)!.Value.Last, days = newer.Use.Days.Count;
                bool sideBySide = Used(newer.Use)!.Value.First <= end;
                if (sideBySide && days - 1 - end <= QuietDays) continue;
                int next = Enumerable.Range(end + 1, days - end - 1).FirstOrDefault(day => newer.Use.Days[day].Total > 0, -1);
                if (next >= 0) found.Add(new(before.Version.Name, newer.Version.Name, (end + next) / 2.0));
            }
        return found.OrderBy(s => s.Day).ToList();
    }
}
