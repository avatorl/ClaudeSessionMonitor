using System.Text.RegularExpressions;
using VitalSignsStrip.Core;

// US dollars per million tokens: input, output, cache write kept 5 minutes, cache write kept an hour, cache read.
// From https://platform.claude.com/docs/en/about-claude/pricing on 2026-12-31.
// shortcut: typed in by hand, so update it when prices change or a model is new; unknown models are listed as not priced.
static class Prices
{
    static readonly ModelPrice Fable51 = new(10, 50, 12.5, 20, 0.25), Fable5 = new(10, 50, 12.5, 20, 1), Fable52 = new(8, 40, 10, 16, 0.2),
        Opus55 = new(4, 20, 5, 8, 0.2), Opus45 = new(5, 25, 6.25, 10, 0.5), Opus4 = new(15, 75, 18.75, 30, 1.5),
        Sonnet55 = new(2, 10, 2.5, 4, 0.1), Sonnet5 = new(2, 10, 2.5, 4, 0.2), Sonnet4 = new(3, 15, 3.75, 6, 0.3);

    static readonly Dictionary<string, ModelPrice> Table = new()
    {
        ["claude-fable-5-2"] = Fable52, ["claude-mythos-5-2"] = Fable52,
        ["claude-fable-5-1"] = Fable51, ["claude-mythos-5-1"] = Fable51,
        ["claude-fable-5"] = Fable5, ["claude-mythos-5"] = Fable5,
        ["claude-opus-5-6"] = Opus55, ["claude-opus-5-5"] = Opus55,
        ["claude-opus-5"] = Opus45, ["claude-opus-4-8"] = Opus45, ["claude-opus-4-7"] = Opus45,
        ["claude-opus-4-6"] = Opus45, ["claude-opus-4-5"] = Opus45,
        ["claude-opus-4-1"] = Opus4, ["claude-opus-4"] = Opus4,
        ["claude-sonnet-5-6"] = Sonnet55, ["claude-sonnet-5-5"] = Sonnet55, ["claude-sonnet-5"] = Sonnet5,
        ["claude-sonnet-4-6"] = Sonnet4, ["claude-sonnet-4-5"] = Sonnet4, ["claude-sonnet-4"] = Sonnet4,
        ["claude-haiku-5-5"] = new(0.1, 0.5, 0.125, 0.2, 0.01, 100_000, new(0.5, 2.5, 0.625, 1, 0.05)),
        ["claude-haiku-4-5"] = new(1, 5, 1.25, 2, 0.1),
    };

    // The prices of those of these models that are known. A release date at the end of a name doesn't change the price.
    public static Dictionary<string, ModelPrice> Of(IEnumerable<string> models)
    {
        var found = new Dictionary<string, ModelPrice>();
        foreach (string model in models)
            if (Table.TryGetValue(Regex.Replace(model, @"-\d{8}$", ""), out var price)) found[model] = price;
        return found;
    }
}
