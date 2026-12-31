// Checks how the colour of a terminal tab is worked out from its drawing, with made-up drawings. "-- tabs" reads the real ones.
using System.Diagnostics;
using System.Windows;
using VitalSignsStrip.Core;

static class TabTests
{
    // The row of tabs in dark and in light colours, and the background of the terminal's text.
    private static readonly TabColour DarkRow = new(0x2E, 0x2E, 0x2E), LightRow = new(0xE8, 0xE8, 0xE8), Text = new(0x0C, 0x0C, 0x0C);

    // Runs all checks. "check" takes a result and what was checked.
    public static void Run(Action<bool, string> check)
    {
        TestMixing(check);
        TestPicture(check);
        TestNames(check);
        TestOtherPlaces(check);
        check(TabColours.PauseFor(true, 0) == TabColours.Often && TabColours.PauseFor(false, 0) == TabColours.Rarely, "a terminal in use is looked at often, others rarely");
        check(TabColours.PauseFor(false, 1) == TabColours.Often && TabColours.PauseFor(true, 9) == TabColours.Rarely, "a failed look is repeated soon, but not for ever");
    }

    private static TabColour Of(int rgb) => new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    // How Windows Terminal draws a tab that is not selected: 77 parts of 255 are its own colour.
    private static TabColour Mixed(TabColour own, TabColour row)
    {
        static byte Mix(byte a, byte b) => (byte)Math.Round((a * 77 + b * 178) / 255.0);
        return new(Mix(own.R, row.R), Mix(own.G, row.G), Mix(own.B, row.B));
    }

    // The chosen colour is found for a selected tab and for the others, and a tab without a colour is recognised as such.
    private static void TestMixing(Action<bool, string> check)
    {
        TabColour? Chosen(TabColour drawn, TabColour row, bool selected, TabColour? text = null) =>
            TabColour.TryWorkOut(drawn, row, text ?? Text, selected, out var chosen) ? chosen : throw new InvalidOperationException("not a tab");

        // Measured on a real terminal: magenta, not selected.
        check(Chosen(Of(0x6D206D), DarkRow, false) is { } real && real.IsCloseTo(Of(0xFF00FF), 3) && real.Name == "magenta", "a real tab that is not selected");
        int[] all = [0xDC143C, 0x4682B4, 0x3CB371, 0xFF8C00, 0xC71585, 0x1E90FF, 0x32CD32, 0xFFFF00, 0x8A2BE2, 0x6A5ACD, 0x00FF00, 0xD2B48C, 0xFF00FF, 0x00FFFF, 0x87CEEB, 0xA9A9A9, 0x008700, 0x000087];
        check(all.All(c => Chosen(Of(c), DarkRow, true) == Of(c)), "selected tabs show their exact colour");
        check(all.All(c => Chosen(Mixed(Of(c), DarkRow), DarkRow, false) is { } found && found.IsCloseTo(Of(c), 3)), "other tabs, dark");
        check(all.All(c => Chosen(Mixed(Of(c), LightRow), LightRow, false) is { } found && found.IsCloseTo(Of(c), 3)), "other tabs, light");

        check(Chosen(DarkRow, DarkRow, false) == null && Chosen(LightRow, LightRow, false) == null, "no colour: looks like the row");
        check(Chosen(Text, DarkRow, true) == null && Chosen(Of(0x300A24), DarkRow, true, Of(0x300A24)) == null, "no colour, selected: looks like the terminal");
        check(Chosen(Of(0x300A24), DarkRow, true) == Of(0x300A24), "the same colour above another terminal was chosen");
        check(!TabColour.TryWorkOut(Of(0xFFFFFF), DarkRow, Text, false, out _), "a drawing that can't be a tab is not guessed");
    }

    // A made-up picture with three tabs: magenta, green and selected, and one without a colour.
    private static void TestPicture(Action<bool, string> check)
    {
        foreach (int scale in new[] { 1, 2 })
        {
            Rect Tab(int number) => new((8 + number * 240) * scale, 8 * scale, 240 * scale, 32 * scale);
            TabColour[] fills = [Mixed(Of(0xFF00FF), DarkRow), Of(0x008700), DarkRow];
            TabColour At(int x, int y)
            {
                if (y >= 40 * scale) return Text;
                int number = (x / scale - 8) / 240;
                var tab = Tab(number);
                // Round corners, white letters in the middle, and one odd point in the upper part of the first tab.
                bool corner = y - tab.Top < 3 * scale && (x - tab.Left < 3 * scale || tab.Right - x <= 3 * scale);
                if (x < tab.Left || number > 2 || y < tab.Top || corner) return DarkRow;
                if (y - tab.Top > 8 * scale && y - tab.Top < 24 * scale) return Of(0xFFFFFF);
                return x == 128 * scale ? Of(0x123456) : fills[number];
            }
            bool Read(int number, bool selected, out TabColour? colour, int width = 1000) => TabColours.TryRead(At, Tab(number), 45 * scale, width * scale, selected, out colour);
            check(Read(0, false, out var first) && first?.Name == "magenta", $"picture x{scale}: a tab that is not selected");
            check(Read(1, true, out var second) && second == Of(0x008700), $"picture x{scale}: the selected tab");
            check(Read(2, false, out var third) && third == null, $"picture x{scale}: a tab without a colour");
            check(!Read(2, false, out _, width: 600), $"picture x{scale}: a tab partly outside is left out");
        }
    }

    // The names are those that a person would use, also for a colour that was only worked out roughly.
    private static void TestNames(Action<bool, string> check)
    {
        // The colours that the menu of a tab offers in Windows Terminal, and some others.
        (int Rgb, string Name)[] known =
        [
            (0xDC143C, "red"), (0x4682B4, "blue"), (0x3CB371, "green"), (0xFF8C00, "orange"), (0x1E90FF, "blue"), (0x32CD32, "green"), (0xFFFF00, "yellow"),
            (0x8A2BE2, "purple"), (0x00FF00, "lime"), (0xFF00FF, "magenta"), (0x00FFFF, "cyan"), (0x87CEEB, "light blue"), (0xA9A9A9, "grey"),
            (0xE81123, "red"), (0x107C10, "green"), (0x0078D4, "blue"), (0x744DA9, "purple"), (0x7A5C00, "brown"), (0xFAFAFA, "white"), (0x003366, "navy"),
        ];
        TabColour dark = new(0x16, 0x1A, 0x21), light = new(0xF3, 0xF7, 0xFC);
        check(new[] { 0xFF00FF, 0x008700, 0x00D7D7, 0x005FD7, 0xD70000, 0x8700AF, 0xFFD700 }.All(c => Of(c).VisibleOn(dark) == Of(c)), "most colours are drawn as they are on a dark window");
        check(new[] { 0xFF00FF, 0x008700, 0x005FD7, 0xD70000, 0x000087 }.All(c => Of(c).VisibleOn(light) == Of(c)), "and on a light one");
        check(Of(0x000087).VisibleOn(dark) is { } navy && navy.B > 0x87 && navy.B > navy.R + 60, "navy is drawn lighter on a dark window, but still blue");
        check(Of(0xFFFF00).VisibleOn(light) is { } yellow && yellow.R < 0xFF && yellow.B == 0, "yellow is drawn darker on a light window, but still yellow");
        check(dark.VisibleOn(dark) != dark && light.VisibleOn(light) != light, "even the colour of the window itself can be seen");
        foreach (var (rgb, name) in known) check(Of(rgb).Name == name, $"the colour {rgb:X6} is called {name}");
    }

    // Sessions outside Windows Terminal are left out: in the desktop app, in an editor, in another terminal or in the background. A
    // terminal window that has just closed does no harm either.
    private static void TestOtherPlaces(Action<bool, string> check)
    {
        SessionInfo Session(int pid, string startedBy, IntPtr window, string job = "") =>
            new(pid, "s" + pid, "Name", "", SessionState.Idle, "", "", DateTime.UtcNow, DateTime.UtcNow, window, [], StartedBy: startedBy, JobId: job);
        SessionInfo[] others = [Session(1, "claude-desktop", 0), Session(2, "sdk-ts", 0), Session(3, "cli", 0), Session(4, "cli", 0, "job"), Session(5, "", 0)];
        // No window has this number.
        SessionInfo[] all = [.. others, Session(6, "cli", 0x7FFFFFF1)];
        var colours = new TabColours(new TerminalLocator());
        bool failed = false;
        try { colours.Look([]); colours.Look(others); colours.Look(all); colours.Look(all); colours.Look([]); }
        catch (Exception) { failed = true; }
        check(!failed, "sessions outside Windows Terminal and a closed terminal cause no error");
        check(all.All(s => colours.Of(s) == null), "sessions outside Windows Terminal have no tab colour");
    }

    // Shows the colour of the tab of each real session for some seconds, and what looking costs. It only reads.
    public static void ShowLive()
    {
        var terminals = new TerminalLocator();
        var colours = new TabColours(terminals);
        var reader = new ClaudeReader(ClaudeReader.DefaultFolder, terminals.Find);
        using var self = Process.GetCurrentProcess();
        string shown = "";
        for (int i = 0; i < 20; i++)
        {
            var sessions = reader.Read().Sessions;
            terminals.LearnTabs(sessions);
            self.Refresh();
            var (clock, used) = (Stopwatch.StartNew(), self.TotalProcessorTime);
            colours.Look(sessions);
            double took = clock.Elapsed.TotalMilliseconds;
            self.Refresh();
            string now = string.Join("\n", sessions.Select(s => $"  {s.Name} | {(colours.Of(s) is { } c ? $"{c.Name} ({c.R:X2}{c.G:X2}{c.B:X2})" : "no colour")}"));
            // Most rounds do nothing, because it is not yet time for the next look.
            if (took > 0.5) Console.WriteLine($"Second {i}: looked for {took:0} ms, {(self.TotalProcessorTime - used).TotalMilliseconds:0} ms of it processor time");
            if (now != shown) Console.WriteLine(shown = now);
            Thread.Sleep(1000);
        }
    }
}
