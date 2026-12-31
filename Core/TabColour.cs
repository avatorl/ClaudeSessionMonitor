// The colour of a terminal tab: how it follows from what is drawn on the screen, and what to call it in words.
namespace VitalSignsStrip.Core;

// A colour as its parts of red, green and blue, 0 to 255 each.
public readonly record struct TabColour(byte R, byte G, byte B)
{
    // Colours with a name. The name of the nearest one is used, so some names stand here more than once: for the colours that
    // Windows Terminal offers in the menu of a tab, and for lighter and darker kinds of the same colour.
    private static readonly (int Rgb, string Name)[] Names =
    [
        (0xD70000, "red"), (0xDC143C, "red"), (0xFF0000, "red"), (0x8B0000, "dark red"),
        (0xFF8700, "orange"), (0xFF8C00, "orange"), (0xFFD700, "yellow"), (0xFFFF00, "yellow"),
        (0x87D700, "lime"), (0x00FF00, "lime"), (0x32CD32, "green"), (0x3CB371, "green"), (0x008700, "green"), (0x005000, "dark green"),
        (0x008787, "teal"), (0x00D7D7, "cyan"), (0x00FFFF, "cyan"), (0x87CEEB, "light blue"),
        (0x005FD7, "blue"), (0x1E90FF, "blue"), (0x4682B4, "blue"), (0x0000FF, "blue"), (0x000087, "navy"),
        (0x8700AF, "purple"), (0x8A2BE2, "purple"), (0x6A5ACD, "purple"), (0xFF00D7, "magenta"), (0xFF00FF, "magenta"), (0xC71585, "magenta"),
        (0xFF87AF, "pink"), (0x875F00, "brown"), (0xD2B48C, "beige"),
        (0x3A3A3A, "dark grey"), (0x8A8A8A, "grey"), (0xA9A9A9, "grey"), (0xFFFFFF, "white"),
    ];

    // What to call this colour. Of two colours, those that look alike to the eye are near each other, not those with similar
    // numbers, so the comparison is made in a scale built for that ("Oklab").
    public string Name
    {
        get
        {
            var (l, a, b) = Seen();
            double DistanceTo(int rgb)
            {
                var (l2, a2, b2) = new TabColour((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb).Seen();
                return (l - l2) * (l - l2) + (a - a2) * (a - a2) + (b - b2) * (b - b2);
            }
            return Names.MinBy(n => DistanceTo(n.Rgb)).Name;
        }
    }

    // Whether no part of the two colours differs by more than "most".
    public bool IsCloseTo(TabColour other, int most) =>
        Math.Abs(R - other.R) <= most && Math.Abs(G - other.G) <= most && Math.Abs(B - other.B) <= most;

    // This colour, or the nearest lighter one on a dark background and the nearest darker one on a light background that stands out
    // enough to draw thin lines with it. "Enough" is a contrast of 2 to 1: most colours are left as they are.
    public TabColour VisibleOn(TabColour background)
    {
        double behind = background.Brightness;
        int end = behind < 0.18 ? 255 : 0;
        for (int percent = 0; percent < 100; percent += 5)
        {
            byte Towards(byte part) => (byte)(part + (end - part) * percent / 100);
            var mixed = new TabColour(Towards(R), Towards(G), Towards(B));
            double here = mixed.Brightness;
            if ((Math.Max(here, behind) + 0.05) / (Math.Min(here, behind) + 0.05) >= 2) return mixed;
        }
        return new((byte)end, (byte)end, (byte)end);
    }

    // How bright the eye sees this colour, from 0 for black to 1 for white.
    private double Brightness => 0.2126 * Light(R) + 0.7152 * Light(G) + 0.0722 * Light(B);

    // How much light a part of a colour gives, 0 to 1. The numbers of a colour are not proportional to that.
    private static double Light(byte part)
    {
        double p = part / 255.0;
        return p <= 0.04045 ? p / 12.92 : Math.Pow((p + 0.055) / 1.055, 2.4);
    }

    // The colour as the eye sees it: how bright, how red or green, how yellow or blue. The numbers are those of the Oklab scale.
    private (double L, double A, double B) Seen()
    {
        double r = Light(R), g = Light(G), b = Light(B);
        double l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        double m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        double s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
        return (0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s,
                1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
                0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s);
    }

    // Works out the colour that was chosen for a tab from what is drawn. Windows Terminal draws the selected tab in that very
    // colour. The others let most of the row behind them shine through, which is calculated away here. "terminal" is the
    // background of the text below: the selected tab has that one if no colour was chosen.
    // Returns false if this can't be the drawing of a tab as expected. "chosen" is empty if the tab has no colour of its own.
    public static bool TryWorkOut(TabColour drawn, TabColour row, TabColour terminal, bool isSelected, out TabColour? chosen)
    {
        chosen = null;
        if (isSelected)
        {
            // Almost black is also the background of a terminal through which the desktop shines: that can't be compared exactly.
            bool isBackground = drawn.IsCloseTo(terminal, 2) || drawn.IsCloseTo(default, 0x18);
            if (!isBackground) chosen = drawn;
            return true;
        }
        if (drawn.IsCloseTo(row, 2)) return true;
        // The share of its own colour in a tab that is not selected. This number is from the source code of Windows Terminal.
        const double share = 77 / 255.0;
        bool possible = true;
        byte Undo(byte mixed, byte behind)
        {
            double own = (mixed - behind * (1 - share)) / share;
            // Rounding can lead a little below 0 or above 255. Much more means that the colours were not mixed like this.
            if (own is < -8 or > 263) possible = false;
            return (byte)Math.Clamp(Math.Round(own), 0, 255);
        }
        var undone = new TabColour(Undo(drawn.R, row.R), Undo(drawn.G, row.G), Undo(drawn.B, row.B));
        if (possible) chosen = undone;
        return possible;
    }
}
