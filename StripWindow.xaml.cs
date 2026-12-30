// The narrow strip shown when the window is collapsed. Click the processor and memory use for the processes, the chart for the
// statistics, the puzzle piece for the extensions, anywhere else for the sessions; drag it to move it along the top edge of any
// monitor; drag its left or right edge to change its width. While a session needs the user, a dot blinks and an orange
// button leads to that session. For a session stopped by an error, the dot and the button are red and the dot does not blink.
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using VitalSignsStrip.Core;
using Forms = System.Windows.Forms;

namespace VitalSignsStrip;

public partial class StripWindow : Window
{
    private Snapshot _snapshot = Snapshot.Empty;
    private bool _dragging, _closed;
    // Where the strip and the mouse were when the user began to drag an edge, in screen pixels.
    private Area _resizeFrom;
    private int _mouseFrom;

    // The strip's width as a multiple of the text size: until the user chooses one, and the smallest that can be chosen.
    // With the smallest, all dots and numbers still fit, with a little text.
    private const double NormalWidth = 42, SmallestWidth = 37;

    // Knows where the strip of the other app is, so that they don't cover each other.
    public StripBand? Band { get; set; }

    private string _message = "";
    private Moment _messageUntil;
    // Everything visible at the last drawing, to notice whether anything changed.
    private object? _shown;
    private long _appearedAt;

    // Prepares the strip and gives it the glass look as soon as Windows has created it.
    public StripWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)!.AddHook(Theme.KeepGlass);
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)!.AddHook(FollowSize);
            Theme.ApplyGlass(this);
        };
    }

    // Alt+F4 would close the strip for good, and a closed window can never be shown again. Exiting the app still works,
    // because closing can't be refused then.
    protected override void OnClosing(CancelEventArgs e) => e.Cancel = true;

    // Only when the app ends. Its windows are closed first and the space at the top of the screen is given back after that,
    // which would move the strip once more. Windows can't move a closed window, and the clean-up would stop with an error.
    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        base.OnClosed(e);
    }

    // Shows the newest look at the PC.
    public void Show(Snapshot snapshot)
    {
        _snapshot = snapshot;
        if (IsVisible) Refresh();
    }

    // Updates colours, counts and the line that says what is going on.
    public void Refresh()
    {
        var t = _snapshot.Totals;

        // Mention what matters most: a message, a session that needs attention, or the work going on. A session is only named
        // if it is the only one working; with more, naming one would be arbitrary, so the text says how many there are.
        var attention = ((App)Application.Current).Attention();
        var working = _snapshot.Sessions.Where(s => s.State == SessionState.Working).ToList();
        bool message = Moment.Now < _messageUntil;
        bool alert = attention.Count > 0 && !message;
        bool alertIsError = alert && attention[0].State == SessionState.Stopped;
        string text = message ? _message
            : alert ? App.AlertText(attention[0])
            : working.Count > 1 ? $"{working.Count} sessions are working"
            : working.Count == 1 ? (working[0].Activity != "" ? $"{working[0].Name}  ·  {working[0].Activity}" : working[0].Name)
            : _snapshot.Sessions.Count == 0 ? "No sessions" : "No session is working";
        // Pointing at the text shows it in full, or the names of the sessions if it only says how many are working.
        string tip = !message && !alert && working.Count > 1 ? string.Join("\n", working.Select(s => s.Name)) : text;

        // Most of the time nothing has changed since a second ago; then there is nothing to draw.
        var now = (t, text, tip, alert, alertIsError, Theme.IsDark);
        if (now.Equals(_shown)) return;
        _shown = now;

        Fill(Needs, NeedsDot, NeedsCount, Tone.NeedsYou, t.NeedsYou);
        Fill(Stopped, StoppedDot, StoppedCount, Tone.Stopped, t.Stopped);
        Fill(Working, WorkingDot, WorkingCount, Tone.Working, t.Working);
        Fill(Idle, IdleDot, IdleCount, Tone.Idle, t.Idle);
        Fill(Agents, AgentDot, AgentCount, Tone.Agent, t.Agents);
        Divider.Visibility = ShowIf(_snapshot.Sessions.Count > 0);
        Theme.Blink(NeedsDot, t.NeedsYou > 0);

        Now.Text = text;
        Now.ToolTip = tip;
        Now.Visibility = ShowIf(!alert);
        Alert.Tag = text;
        Alert.SetResourceReference(BackgroundProperty, alertIsError ? "AlertStopped" : "Alert");
        Alert.Visibility = ShowIf(alert);
        AutomationProperties.SetName(Alert, text);
        AutomationProperties.SetName(this, $"{t.NeedsYou} waiting for you, {t.Stopped} stopped, {t.Working} working, {t.Idle} idle, {t.Agents} agents running. {text}");
    }

    // Shows one dot with its count, or neither if the count is zero.
    private static void Fill(UIElement item, Shape dot, TextBlock number, Tone tone, int count)
    {
        item.Visibility = ShowIf(count > 0);
        dot.Fill = Theme.Dot(tone);
        number.Text = count.ToString();
    }

    // Something hidden takes up no room.
    private static Visibility ShowIf(bool condition) => condition ? Visibility.Visible : Visibility.Collapsed;

    // Shows the processor and memory use. A number without a text is hidden.
    public void ShowUsage((string? Text, Brush? Colour) cpu, (string? Text, Brush? Colour) memory)
    {
        Theme.ShowNumber(Cpu, CpuValue, cpu);
        Theme.ShowNumber(Memory, MemoryValue, memory);
    }

    // Shows how many processes don't respond, or nothing if all do.
    public void ShowFrozen(int count)
    {
        Frozen.Visibility = ShowIf(count > 0);
        FrozenCount.Text = count.ToString();
        Frozen.ToolTip = count == 1 ? "1 frozen process. Click to see it." : $"{count} frozen processes. Click to see them.";
    }

    // Shows which sounds are on, or hides the button if there is no plugin that makes sounds.
    public void ShowSound(SoundMode? mode) => Theme.ShowSound(Sound, mode);

    // Shows a message instead of the current activity for a few seconds.
    public void Say(string message)
    {
        _message = message;
        _messageUntil = Moment.Now + TimeSpan.FromSeconds(8);
        if (IsVisible) Refresh();
    }

    // The strip can appear right under the mouse. After a double click on the window's title bar, the second click would
    // land on it and undo the first, so clicks are ignored for half a second.
    private bool JustAppeared => Environment.TickCount64 - _appearedAt < 500;

    // The orange or red button goes straight to the session it names.
    private void AlertClicked(object sender, RoutedEventArgs e)
    {
        if (!JustAppeared) ((App)Application.Current).GoToWaiting();
    }

    // The loudspeaker switches the sounds of all sessions to the next setting.
    private void SoundClicked(object sender, RoutedEventArgs e)
    {
        if (!JustAppeared) ((App)Application.Current).SwitchSound();
    }

    // Appears where the user left it. The very first time, that is the top centre of the monitor the main window is on.
    public void ShowOnMonitorOf(Window main)
    {
        _appearedAt = Environment.TickCount64;
        Refresh();
        var monitor = StripBand.AreaOf(main);
        bool first = Settings.Current is not { StripLeft: not null, StripTop: not null };
        if (first) RememberPlace(monitor.Left + (monitor.Width - SizeAt(monitor.Left, monitor.Top).Width) / 2, monitor.Top);
        // Once before appearing, so that it doesn't flash up elsewhere, and once after, because WPF may change the size then.
        StayInPlace();
        Show();
        StayInPlace();
    }

    // Tells a click from a drag: a click leaves the strip where it was and expands it.
    private void Pressed(object sender, MouseButtonEventArgs e)
    {
        if (JustAppeared) return;
        // Which part was pressed. Taken from the click itself, because the mouse may have moved on meanwhile.
        bool processes = e.OriginalSource is Visual pressed && (pressed == UsagePart || UsagePart.IsAncestorOf(pressed));
        bool statistics = e.OriginalSource is Visual icon && (icon == StatisticsPart || StatisticsPart.IsAncestorOf(icon));
        bool extensions = e.OriginalSource is Visual piece && (piece == ExtensionsPart || ExtensionsPart.IsAncestorOf(piece));
        var before = Desktop.PlaceOf(this);
        _dragging = true;
        try { DragMove(); } // returns when the mouse button is released
        // After a very quick click the button is already up again. That is simply a click.
        catch (InvalidOperationException) { }
        finally { _dragging = false; }
        var after = Desktop.PlaceOf(this);
        if (Math.Abs(after.Left - before.Left) < 4 && Math.Abs(after.Top - before.Top) < 4)
        {
            if (processes) ((App)Application.Current).ShowProcesses();
            else if (statistics) ((App)Application.Current).ShowStatistics();
            else if (extensions) ((App)Application.Current).ShowSkills();
            else ((App)Application.Current).ShowWindow();
        }
        else
        {
            var monitor = StripBand.AreaOf(this);
            RememberPlace(Math.Max(monitor.Left, Math.Min(after.Left, monitor.Right - after.Width)), monitor.Top);
        }
        StayInPlace();
    }

    // Notes the strip's place in the settings, so it returns there after a restart.
    private static void RememberPlace(int left, int top) => (Settings.Current.StripLeft, Settings.Current.StripTop) = (left, top);

    // The user takes hold of the left or right edge.
    private void ResizeStarted(object sender, DragStartedEventArgs e) => (_resizeFrom, _mouseFrom) = (Desktop.PlaceOf(this), Forms.Cursor.Position.X);

    // The edge follows the mouse, and the opposite edge stays where it is. This is the only thing that changes the width.
    private void Resizing(object sender, DragDeltaEventArgs e)
    {
        var from = _resizeFrom;
        double scale = Desktop.ScaleAt(from.Left, from.Top);
        int smallest = (int)Math.Round(SmallestWidth * Settings.Current.FontSize * scale);
        var (left, width) = Placement.Resize(from, Forms.Cursor.Position.X - _mouseFrom, sender == LeftEdge, smallest,
            StripBand.AreaAt(from.Left, from.Top), StripBand.GapAt(from.Left, from.Top));
        if (width == Desktop.PlaceOf(this).Width) return;
        Settings.Current.StripWidth = width / scale;
        RememberPlace(left, from.Top);
        StayInPlace();
    }

    // How large the strip is on the monitor at this point, in pixels. What it shows plays no part. It is never wider than
    // the monitor.
    private static (int Width, int Height) SizeAt(int left, int top)
    {
        double font = Settings.Current.FontSize, scale = Desktop.ScaleAt(left, top);
        double width = Math.Max(SmallestWidth * font, Settings.Current.StripWidth ?? NormalWidth * font);
        int room = StripBand.AreaAt(left, top).Width - 2 * StripBand.GapAt(left, top);
        return (Math.Min((int)Math.Round(width * scale), room), (int)Math.Round(2 * font * scale));
    }

    // WPF resizes the strip by itself when it arrives on a monitor with other scaling. Windows sends this message once the
    // strip really has its new size, and then the right size and place are restored. WPF's own "SizeChanged" comes too early.
    private IntPtr FollowSize(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int moved = 0x0003, resized = 0x0005, displayChanged = 0x007E, scalingChanged = 0x02E0;
        if (message is displayChanged or scalingChanged) RedrawSoon();
        // Something else can move the strip too: Windows pushes windows out of the band while monitors disconnect and
        // return, for example after standby. Such a move is undone. The strip's own moves end here without a change.
        // Moved right after this message, because Windows is still busy with the window.
        if (message is moved or resized) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Send, StayInPlace);
        return IntPtr.Zero;
    }

    // Waits until the monitors have settled after a change before the strip is drawn afresh.
    private System.Windows.Threading.DispatcherTimer? _redraw;

    // After a monitor was disconnected and connected again, the strip can keep a picture made for the other monitor:
    // parts of it are missing, or it is stretched with too large text, although its size is right. Hiding the window for
    // a moment makes it draw everything again. Each further change restarts the wait, so this happens once.
    private void RedrawSoon()
    {
        if (_redraw == null)
        {
            _redraw = new() { Interval = TimeSpan.FromSeconds(2) };
            _redraw.Tick += async (_, _) =>
            {
                _redraw.Stop();
                if (!IsVisible) return;
                const int hide = 0, showWithoutFocus = 8;
                IntPtr window = new WindowInteropHelper(this).Handle;
                ShowWindow(window, hide);
                await Task.Delay(200);
                // The app may have hidden the strip meanwhile; then it stays hidden.
                if (IsVisible) ShowWindow(window, showWithoutFocus);
                StayInPlace();
            };
        }
        _redraw.Stop();
        _redraw.Start();
    }

    // Asks Windows to hide or show a window, without WPF treating the strip as closed or reopened.
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int how);

    // Puts the strip where the user left it, with the width the user chose, against the top edge of that monitor. It moves
    // aside only as far and as long as needed: when it is too wide for that place, or while the monitor is disconnected.
    public void StayInPlace()
    {
        if (_closed || _dragging || Settings.Current is not { StripLeft: { } left, StripTop: { } top }) return;
        var (width, height) = SizeAt(left, top);
        var (x, y) = Placement.Strip(left, top, width, [StripBand.AreaAt(left, top)], StripBand.GapAt(left, top));
        // The saved place stays the goal, so the strip returns to it when the other one no longer needs the room.
        if (Band != null) x = Band.MakeRoom(x, y, IsVisible ? width : 0);
        var place = new Area(x, y, x + width, y + height);
        if (Desktop.PlaceOf(this) != place) Desktop.Move(this, place);
    }
}
