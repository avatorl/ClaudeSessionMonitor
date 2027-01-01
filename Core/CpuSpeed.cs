// What is known about how fast the processor runs, and the words for it: the line under the pies of the process list, and the
// note that appears when the mouse points at it. No Windows calls, so that every case can be tested.
namespace VitalSignsStrip.Core;

// Windows' power modes, in Windows' own order and numbers. Unknown: Windows has not told it.
public enum PowerMode { Unknown = -1, EnergySaver, BestEfficiency, Balanced, HighPerformance, BestPerformance, Game, MixedReality }

// Where the power comes from. "Percent" and the energy in watt-hours are empty if unknown. "Watts" is what flows into the battery
// (above 0) or out of it (below 0); empty if unknown.
public sealed record PowerSource(bool PluggedIn, int? Percent, double? Left = null, double? Full = null, double? Watts = null);

// One result. "Speed" is a multiple of the base speed: 1.9 means almost twice as fast. It is the average while the processor was
// working, and empty if not known yet. "Measurable" is false on a PC that doesn't tell the speed. "Source" is empty without a battery.
public sealed record CpuSpeed(double? Speed, double BaseGhz, int? Use)
{
    public bool Measurable { get; init; } = true;
    public bool HeldBack { get; init; }
    public PowerMode Mode { get; init; } = PowerMode.Unknown;
    public PowerSource? Source { get; init; }
    // The power the processor uses, and the temperature of the warmest sensor that Windows knows. Many PCs tell neither.
    public double? Watts { get; init; }
    public double? Celsius { get; init; }
    // Whether Windows itself says that it slows the processor down because of heat.
    public bool LimitedByHeat { get; init; }

    // From this use on the processor counts as busy. Below it, a low speed only saves power.
    public const int Busy = 50;
    // Slower than this counts as below the base speed. A little less than 1, because the measuring is not exact.
    public const double Slow = 0.95;
    // And faster than this as above it.
    private const double Fast = 1.05;
    // It has to be busy and slow for this long without a break before the app speaks of it. Short dips are normal.
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);
    // From this temperature on, heat is named as the probable reason.
    public const int Hot = 90;

    // The speed in numbers, such as "4.5 GHz".
    public string Ghz => Speed is { } speed ? $"{speed * BaseGhz:0.0} GHz" : "– GHz";

    // The speed inside a sentence, for the bottom line of a narrow window.
    public string Short => HeldBack ? $"held back: {Ghz}" : Ghz;

    // The written part of the line: the speed and the power mode. What is not known is left out. The spaces inside a part hold it
    // together (\u00A0), so that a line with large text only breaks between two parts.
    public string Line => string.Join("  ·  ", new[] { HeldBack ? $"Held back: {Ghz}" : Ghz, NameOf(Mode) }.Where(part => part != "").Select(part => part.Replace(' ', '\u00A0')));

    // The whole line in words, for screen readers. On screen, the power source is only a sign.
    public string Spoken => Line + (Source is { } source ? "  ·  " + (source.PluggedIn ? "Plugged in" : "On battery") : "");

    // Windows' sign of a battery that is as full as this one, in ten steps, or with a cross if the level is unknown.
    public static string BatterySign(int? percent) => percent is not { } level ? "\uE996"
        : (int)Math.Round(level / 10.0) is var step and < 10 ? ((char)(0xE850 + Math.Max(0, step))).ToString() : "\uE83F";

    // The names that Windows 11 uses in its own settings, as far as they stand there.
    public static string NameOf(PowerMode mode) => mode switch
    {
        PowerMode.EnergySaver => "Energy saver",
        PowerMode.BestEfficiency => "Best power efficiency",
        PowerMode.Balanced => "Balanced",
        PowerMode.HighPerformance => "High performance",
        PowerMode.BestPerformance => "Best performance",
        PowerMode.Game => "Game mode",
        PowerMode.MixedReality => "Mixed reality",
        _ => "",
    };

    // The whole note as one text, for screen readers. On screen, its three parts look different.
    public string Explanation => string.Join("\n", new[] { Meaning, About, Facts }.Where(part => part != ""));

    // What the base speed is. Only an addition, so it is shown small and grey.
    public string About => Measurable ? "The base speed is what the processor is made to keep up during long, heavy work. It goes faster while heat and power allow." : "";

    // The other facts, a line each.
    public string Facts
    {
        get
        {
            var lines = new List<string>();
            if (NameOf(Mode) is { Length: > 0 } mode) lines.Add($"Power mode: {mode}");
            if (Source is { } source) lines.Add(Words(source));
            if (Watts is { } watts) lines.Add($"The processor uses {watts:0.0} W");
            if (Celsius is { } celsius) lines.Add($"Warmest sensor in the PC: about {celsius:0} °C");
            if (LimitedByHeat && !HeldBack) lines.Add("Windows limits the processor's speed at the moment because of heat.");
            return string.Join("\n", lines);
        }
    }

    // What the speed means at the moment.
    public string Meaning
    {
        get
        {
            string normal = $"its base speed of {BaseGhz:0.0} GHz";
            if (!Measurable) return "Windows doesn't tell the processor's speed on this PC.";
            if (Speed is not { } speed) return "The processor's speed is being measured.";
            if (HeldBack) return $"Held back: the processor is busy, but has been slower than {normal} for at least {Patience.TotalSeconds:0} seconds. {Reason}";
            if (speed > Fast) return $"Fast: {speed:0.0} times {normal}.";
            if (speed >= Slow) return $"Normal speed: about {normal}.";
            return Use < Busy ? $"Slower than {normal}, to save power while there is little to do. This is normal."
                : $"Slower than {normal} at the moment.";
        }
    }

    // Why the processor is probably held back. Windows doesn't tell the exact reason, so this goes by what else is known, the
    // surest first.
    private string Reason =>
        LimitedByHeat ? "Windows says that this is because of heat."
        : Mode is PowerMode.EnergySaver or PowerMode.BestEfficiency ? $"The power mode \"{NameOf(Mode)}\" is the probable reason."
        : Celsius >= Hot ? "Heat is the probable reason."
        : Source is { PluggedIn: false } ? "The PC runs on battery, which may be the reason."
        : "Windows doesn't tell why. The usual reasons are heat and a limit on the power it may use.";

    // The power source in words, such as "Plugged in, battery 83% (42 of 50 Wh), not charging".
    private static string Words(PowerSource source)
    {
        string text = source.PluggedIn ? "Plugged in, battery " : "On battery, ";
        text += source.Percent is { } percent ? $"{percent}%" : "level unknown";
        if (source is { Left: { } left, Full: { } full }) text += $" ({left:0} of {full:0} Wh)";
        return text + source switch
        {
            // Less than half a watt is next to nothing.
            { Watts: > 0.5 and var into } => $", charging with {into:0} W",
            { Watts: < -0.5 and var from } => $", using {-from:0} W",
            { PluggedIn: true, Watts: not null, Percent: < 100 } => ", not charging",
            _ => "",
        };
    }
}

// Decides whether the processor is held back: busy, and yet slower than its base speed, for long enough.
public sealed class SlowWatch
{
    private TimeSpan _slow;

    // Takes one result with the time it covers.
    public bool Add(int? use, double? speed, TimeSpan time)
    {
        _slow = use >= CpuSpeed.Busy && speed < CpuSpeed.Slow ? _slow + time : TimeSpan.Zero;
        return _slow >= CpuSpeed.Patience;
    }

    public void Reset() => _slow = TimeSpan.Zero;
}
