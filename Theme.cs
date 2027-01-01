// Colours, text sizes and the glass effect shared by the main window and the strip.
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using VitalSignsStrip.Core;
using Microsoft.Win32;

namespace VitalSignsStrip;

// What a coloured dot stands for. The list and the strip use the same colours. The tray icon always uses the dark-mode ones,
// which App.UpdateIcon repeats.
public enum Tone { Working, NeedsYou, Stopped, Idle, Agent, Faded }

// The look of both views: colours, text sizes, glass and blinking.
public static class Theme
{
    private static readonly Dictionary<Tone, Brush> Dots = [], Inks = [];

    public static bool IsDark { get; private set; } = true;

    // The colour of a dot, and the matching text colour (darker in light mode so that it stays readable).
    public static Brush Dot(Tone tone) => Dots[tone];
    public static Brush Ink(Tone tone) => Inks[tone];

    // The colour of a terminal tab as the ink of a sign. One that could hardly be seen on the window is made lighter or darker.
    // The two colours are those of the window itself; see "Tint" below.
    public static Brush TabInk(TabColour tab)
    {
        var c = tab.VisibleOn(IsDark ? new(0x16, 0x1A, 0x21) : new(0xF3, 0xF7, 0xFC));
        return Frozen(new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B)));
    }

    // The colour of the processor and memory use: orange from 75%, red from 90%, otherwise the normal text colour (nothing).
    public static Brush? UsageInk(int? percent) => percent switch
    {
        >= 90 => Ink(Tone.Stopped),
        >= 75 => Ink(Tone.NeedsYou),
        _ => null,
    };

    // The colour of the dot that says how long ago a skill was used: green for today, then more and more yellow until the last
    // of the days that count, and red after that.
    public static Brush UseDot(int days, int last)
    {
        if (days > last) return Dot(Tone.Stopped);
        Color fresh = ((SolidColorBrush)Dot(Tone.Working)).Color, old = ((SolidColorBrush)Dot(Tone.Agent)).Color;
        byte Between(byte a, byte b) => (byte)(a + (b - a) * days / last);
        return Frozen(new SolidColorBrush(Color.FromRgb(Between(fresh.R, old.R), Between(fresh.G, old.G), Between(fresh.B, old.B))));
    }

    // Fills in one of those numbers, or hides it together with its label if there is no text.
    public static void ShowNumber(UIElement whole, TextBlock number, (string? Text, Brush? Colour) use)
    {
        whole.Visibility = use.Text == null ? Visibility.Collapsed : Visibility.Visible;
        number.Text = use.Text ?? "";
        if (use.Colour != null) number.Foreground = use.Colour;
        // Back to the normal text colour, which follows the dark or light theme.
        else number.ClearValue(TextBlock.ForegroundProperty);
    }

    // Gives a sound button the icon and explanation for this setting, or hides it if there is none.
    public static void ShowSound(Button button, SoundMode? mode)
    {
        // This is called every second, but there is rarely anything to change.
        if (Equals(button.Tag, mode)) return;
        button.Tag = mode;
        button.Visibility = mode == null ? Visibility.Collapsed : Visibility.Visible;
        // The icons are a loudspeaker, a bell and a crossed-out loudspeaker.
        (button.Content, string tip) = mode switch
        {
            SoundMode.On => ("\uE767", "Claude's sounds are on. Click for important alerts only."),
            SoundMode.Alerts => ("\uEA8F", "Only important alerts make a sound. Click to turn all sounds off."),
            _ => ("\uE74F", "Claude's sounds are off. Click to turn them on."),
        };
        button.ToolTip = tip;
        AutomationProperties.SetName(button, tip);
        button.SetResourceReference(Control.ForegroundProperty, mode == SoundMode.Off ? "Muted" : "Text");
    }

    // Recalculates everything from the settings. The window and the strip refer to these values by name and change at once.
    public static void Apply()
    {
        var settings = Settings.Current;
        IsDark = settings.Theme switch
        {
            ThemeChoice.Dark => true,
            ThemeChoice.Light => false,
            _ => WindowsUsesDarkApps(),
        };

        Tones(Tone.Working, "#3DDC84", "#16A34A", "#11703A");
        Tones(Tone.NeedsYou, "#FF7B54", "#E4501B", "#B53A0C");
        Tones(Tone.Stopped, "#FF4F6D", "#D11A3A", "#B0132F");
        Tones(Tone.Idle, "#A3AAB5", "#7B8492", "#4F5764");
        Tones(Tone.Agent, "#FFD84A", "#E3AC00", "#7A5A00");
        Tones(Tone.Faded, "#7F8692", "#A4ABB6", "#5C6471");

        var r = Application.Current.Resources;
        // The name of a program that does not respond.
        r["Hung"] = Ink(Tone.Stopped);
        // What is wrong with an MCP server.
        r["Trouble"] = Ink(Tone.NeedsYou);
        r["Text"] = Solid(IsDark ? "#F4F6F9" : "#12161C");
        // The lines of the process list that add up several things, their bars and their piece of the pies.
        r["Rest"] = Solid(IsDark ? "#C0C6D0" : "#7B8492");
        // Fainter than "Rest": processes within a program that use next to nothing.
        r["Faint"] = Solid(IsDark ? "#707887" : "#A6ADB8");
        r["Muted"] = Solid(IsDark ? "#C0C6D0" : "#414957");
        r["Hover"] = Solid(IsDark ? "#26FFFFFF" : "#1F000000");
        r["Badge"] = Solid(IsDark ? "#30FFFFFF" : "#24000000");
        // The band behind the heading of a group in the extensions: a faint blue.
        r["Section"] = Solid(IsDark ? "#403B82C4" : "#609CCBF2");
        r["Menu"] = Solid(IsDark ? "#23272F" : "#FBFCFE");
        r["Line"] = Solid(IsDark ? "#40FFFFFF" : "#38000000");
        r["Link"] = Solid(IsDark ? "#6CB8F5" : "#0B5CAD");
        r["Alert"] = Solid("#C2410C");
        r["AlertStopped"] = Solid("#A8122E");
        r["Accent"] = Solid(IsDark ? "#3B82C4" : "#9CCBF2");
        // The same blue for text. In light colours the bars are too pale to read as letters, so it is darker there.
        r["AccentText"] = IsDark ? r["Accent"] : r["Link"];
        // The word "Claude" where it is highlighted: the orange of Claude's logo, darker in light colours to be readable there.
        // It is softer than the orange that means "needs you".
        r["ClaudeInk"] = Solid(IsDark ? "#D97757" : "#AD4B28");
        // The four kinds of tokens in the statistics: input, output, cache write and cache read. Chosen so that they can
        // also be told apart with colour blindness, in the order in which they stand in a bar.
        r["Kind0"] = Solid(IsDark ? "#5F6775" : "#5C6370");
        // The same blue as the bars of the process list.
        r["Kind1"] = r["Accent"];
        r["Kind2"] = Solid(IsDark ? "#6FAE3A" : "#4FA81E");
        r["Kind3"] = Solid(IsDark ? "#A9B0BC" : "#A3AAB6");

        // The tint lies over the blurred desktop. The more transparent, the more of the desktop shines through.
        var tint = (Color)ColorConverter.ConvertFromString(IsDark ? "#161A21" : "#F3F7FC");
        tint.A = (byte)(255 * (1 - settings.Transparency / 100 * 0.8));
        r["Tint"] = Frozen(new SolidColorBrush(tint));

        // The Aero shine: a bright upper half that ends in a soft edge.
        Color White(int alpha) => Color.FromArgb((byte)alpha, 255, 255, 255);
        int shine = IsDark ? 1 : 3;
        r["Gloss"] = Frozen(new LinearGradientBrush(
            [new(White(58 * shine), 0), new(White(26 * shine), 0.48), new(White(8 * shine), 0.52), new(White(0), 1)], 90));

        r["SizeTitle"] = settings.FontSize + 1;
        r["SizeBody"] = settings.FontSize;
        r["SizeSmall"] = settings.FontSize - 2;
        // Explanations inside a tooltip that only add something.
        r["SizeNote"] = Math.Max(10, settings.FontSize - 4);
        r["SizePieRingNote"] = Math.Max(10, settings.FontSize - 4);
        r["StripHeight"] = settings.FontSize * 2;
    }

    // Turns a window into dark or light blurred glass with rounded corners. Call again after a theme change.
    public static void ApplyGlass(Window window)
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        if (HwndSource.FromHwnd(handle)?.CompositionTarget is { } target) target.BackgroundColor = Colors.Transparent;
        SetAttribute(handle, 20 /* dark mode */, IsDark ? 1 : 0);
        SetAttribute(handle, 33 /* corners */, 2 /* rounded */);
        SetAttribute(handle, 38 /* background */, 3 /* acrylic, Windows 11's blurred glass */);
    }

    // Windows normally turns the glass solid when a window loses focus. This monitor is mostly looked at while
    // another program has the focus, so tell Windows to keep drawing it as active.
    public static IntPtr KeepGlass(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int activationChanged = 0x0086;
        if (message != activationChanged || wParam != IntPtr.Zero) return IntPtr.Zero;
        handled = true;
        return DefWindowProc(window, message, 1, lParam);
    }

    // Everything that is blinking now, and the timer that makes it blink.
    private static readonly HashSet<FrameworkElement> Blinkers = [];
    private static readonly DispatcherTimer BlinkTimer = CreateBlinkTimer();

    // Makes something blink, or stops it. If the user switched off animations in Windows, it stays steady.
    public static void Blink(FrameworkElement element, bool on)
    {
        if (!on || !SystemParameters.ClientAreaAnimation) StopBlinking(element, null);
        else if (Blinkers.Add(element))
        {
            element.Unloaded += StopBlinking;
            BlinkTimer.Start();
        }
    }

    // Leaves the element steady and fully visible. This also runs by itself when the element disappears from the window.
    private static void StopBlinking(object sender, RoutedEventArgs? e)
    {
        var element = (FrameworkElement)sender;
        if (!Blinkers.Remove(element)) return;
        element.Unloaded -= StopBlinking;
        element.Opacity = 1;
        if (Blinkers.Count == 0) BlinkTimer.Stop();
    }

    // One timer switches everything between bright and faint. A smooth fade would keep the processor busy all the time.
    private static DispatcherTimer CreateBlinkTimer()
    {
        bool faint = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(0.5) };
        timer.Tick += (_, _) =>
        {
            faint = !faint;
            foreach (var element in Blinkers) if (element.IsVisible) element.Opacity = faint ? 0.15 : 1;
        };
        return timer;
    }

    // Reads (never changes) the Windows setting "Choose your default app mode".
    private static bool WindowsUsesDarkApps() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    // Sets the dot and text colour of one meaning. In dark mode they are the same.
    private static void Tones(Tone tone, string dark, string lightDot, string lightInk)
    {
        Dots[tone] = Solid(IsDark ? dark : lightDot);
        Inks[tone] = Solid(IsDark ? dark : lightInk);
    }

    // Makes a plain colour from its code. With eight digits, the first two say how opaque it is.
    private static Brush Solid(string color) => Frozen(new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)));

    // Makes a colour unchangeable, which lets WPF draw it with less work.
    private static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    // Asks Windows to change one detail of how it draws the window. A refusal only affects the look, so it is ignored.
    private static void SetAttribute(IntPtr window, int attribute, int value) =>
        _ = DwmSetWindowAttribute(window, attribute, ref value, sizeof(int));

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")] private static extern IntPtr DefWindowProc(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
}

// Lets the list's layout file say "blink while this is true" for the dot of a row.
public static class Blinking
{
    public static readonly DependencyProperty OnProperty = DependencyProperty.RegisterAttached("On", typeof(bool), typeof(Blinking),
        new PropertyMetadata(false, (element, change) => Theme.Blink((FrameworkElement)element, (bool)change.NewValue)));

    // WPF finds these two by their names when it reads the layout file.
    public static bool GetOn(UIElement element) => (bool)element.GetValue(OnProperty);
    public static void SetOn(UIElement element, bool value) => element.SetValue(OnProperty, value);
}
