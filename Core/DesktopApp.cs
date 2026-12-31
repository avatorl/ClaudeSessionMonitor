// Opens sessions in the Claude desktop app. The app has no terminal tab to switch to, but it registers its own kind of link
// ("claude://") with Windows, and one of those links opens a particular session.
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace VitalSignsStrip.Core;

public static partial class DesktopApp
{
    // The word by which Claude Code's session files say that the desktop app started a session.
    public const string StartedBy = "claude-desktop";

    // The desktop app's own numbers for sessions look like this. Nothing else may become part of a link.
    [GeneratedRegex(@"\Alocal_[A-Za-z0-9-]{1,64}\z")] private static partial Regex ProperNumber();

    // Whether this is a number that the desktop app can find a session by.
    public static bool CanFind(string desktopId) => ProperNumber().IsMatch(desktopId);

    // The link that opens a session. Without a proper number it is the link that only brings the app's window to the front.
    public static string LinkTo(string desktopId) =>
        CanFind(desktopId) ? $"claude://code/continue?session={desktopId}" : "claude://code/main-window";

    // Whether the desktop app made this folder itself, because the user started a session without choosing one.
    // Such a folder has a long technical path that tells the user nothing.
    public static bool IsOwnFolder(string folder) => folder.Replace('\\', '/').Contains("/scratch-workspaces/", StringComparison.OrdinalIgnoreCase);

    // Asks Windows to open the link, which brings the desktop app to the front. Fails with a Win32Exception if no program is
    // registered for such links. The app gives no answer, so whether it really shows the session can't be known here.
    // WARNING: hands a text to Windows to open, which could start any program if the text were harmful. LinkTo therefore only
    // makes links of the two fixed forms above, and refuses numbers that contain anything unusual.
    public static void Show(string desktopId)
    {
        using var process = Process.Start(new ProcessStartInfo(LinkTo(desktopId)) { UseShellExecute = true });
    }
}
