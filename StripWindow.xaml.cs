// The narrow strip shown when the window is collapsed. Click it to expand; drag it to move it along the top edge of any
// monitor. While a session needs the user, a dot blinks and an orange button leads to that session. For a session stopped
// by an error, the dot and the button are red and the dot does not blink.
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using ClaudeSessionMonitor.Core;

namespace ClaudeSessionMonitor;

public partial class StripWindow : Window
{
    private Snapshot _snapshot = Snapshot.Empty;
    private bool _dragging;
    private string _message = "";
    private DateTime _messageUntil;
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
            Theme.ApplyGlass(this);
        };
    }

    // Alt+F4 would close the strip for good, and a closed window can never be shown again. Exiting the app still works,
    // because closing can't be refused then.
    protected override void OnClosing(CancelEventArgs e) => e.Cancel = true;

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
        bool message = DateTime.UtcNow < _messageUntil;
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

    // Shows which sounds are on, or hides the button if there is no plugin that makes sounds.
    public void ShowSound(SoundMode? mode) => Theme.ShowSound(Sound, mode);

    // Shows a message instead of the current activity for a few seconds.
    public void Say(string message)
    {
        _message = message;
        _messageUntil = DateTime.UtcNow.AddSeconds(8);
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

    private void SoundClicked(object sender, RoutedEventArgs e)
    {
        if (!JustAppeared) ((App)Application.Current).SwitchSound();
    }

    // Appears where the user left it. The very first time, that is the top centre of the monitor the main window is on.
    public void ShowOnMonitorOf(Window main)
    {
        _appearedAt = Environment.TickCount64;
        Refresh();
        var monitor = Desktop.MonitorOf(main);
        bool first = Settings.Current is not { StripLeft: not null, StripTop: not null };
        // Go to the right monitor before appearing, because its scaling decides how wide the strip becomes.
        if (first) Desktop.Move(this, monitor, keepSize: true);
        else StayInPlace();
        Show();
        // The first time, Windows reserves room for a title bar the strip does not have. Asking again gives the right size.
        SizeToContent = SizeToContent.Manual;
        SizeToContent = SizeToContent.WidthAndHeight;
        UpdateLayout();
        if (first) RememberPlace(monitor.Left + (monitor.Width - Desktop.PlaceOf(this).Width) / 2, monitor.Top);
        StayInPlace();
    }

    // Tells a click from a drag: a click leaves the strip where it was and expands it.
    private void Pressed(object sender, MouseButtonEventArgs e)
    {
        if (JustAppeared) return;
        var before = Desktop.PlaceOf(this);
        _dragging = true;
        try { DragMove(); } // returns when the mouse button is released
        // After a very quick click the button is already up again. That is simply a click.
        catch (InvalidOperationException) { }
        finally { _dragging = false; }
        var after = Desktop.PlaceOf(this);
        if (Math.Abs(after.Left - before.Left) < 4 && Math.Abs(after.Top - before.Top) < 4) ((App)Application.Current).ShowWindow();
        else
        {
            var monitor = Desktop.MonitorOf(this);
            RememberPlace(Math.Max(monitor.Left, Math.Min(after.Left, monitor.Right - after.Width)), monitor.Top);
        }
        StayInPlace();
    }

    // Notes the strip's place in the settings, so it returns there after a restart.
    private static void RememberPlace(int left, int top) => (Settings.Current.StripLeft, Settings.Current.StripTop) = (left, top);

    // The strip grows and shrinks with its content. While it is being dragged, the user decides where it is.
    private void Resized(object sender, SizeChangedEventArgs e) => StayInPlace();

    // Puts the strip where the user left it, against the top edge of that monitor. It moves aside only as far and as long
    // as needed: when it is too wide for that place, or while the monitor is disconnected.
    public void StayInPlace()
    {
        if (_dragging || Settings.Current is not { StripLeft: { } left, StripTop: { } top }) return;
        var now = Desktop.PlaceOf(this);
        var (x, y) = Placement.Strip(left, top, now.Width, Desktop.Monitors());
        if ((now.Left, now.Top) != (x, y)) Desktop.Move(this, new(x, y, x, y), keepSize: true);
    }
}
