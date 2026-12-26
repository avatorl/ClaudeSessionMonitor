// The window that lists sessions and subagents, and jumps to a session's terminal tab when a row is clicked
// or its number is pressed. It also holds the settings.
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using ClaudeSessionMonitor.Core;
using Microsoft.Win32;

namespace ClaudeSessionMonitor;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<Row> _rows = [];
    private Snapshot _snapshot = Snapshot.Empty;
    private string _message = "";
    private DateTime _messageUntil;
    // Where the app itself put the window. While it is still there, the user has not moved it.
    private Area? _putAt;

    // Prepares the window: the list, the settings panel, and the reactions to messages from Windows.
    public MainWindow()
    {
        InitializeComponent();
        List.ItemsSource = _rows;
        SettingsPanel.DataContext = Settings.Current;
        // The version comes from the project file, through the app itself.
        VersionLink.Content = $"Version {typeof(App).Assembly.GetName().Version?.ToString(3)}";
        // Press the choice buttons that match the saved settings.
        foreach (RadioButton b in ThemeChoices.Children) b.IsChecked = (string)b.Tag == Settings.Current.Theme.ToString();
        foreach (RadioButton b in ShortcutChoices.Children) b.IsChecked = (string)b.Tag == Settings.Current.Shortcut.ToString();
        SourceInitialized += (_, _) =>
        {
            var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)!;
            source.AddHook(Theme.KeepGlass);
            source.AddHook(CollapseOnTitleClick);
            source.AddHook(MaximizeInsideTaskbar);
            source.AddHook(RememberAfterMove);
            Theme.ApplyGlass(this);
        };
    }

    private static App App => (App)Application.Current;

    // Collapses the window when its title bar is clicked, like old Winamp. Dragging the title bar still moves it.
    private IntPtr CollapseOnTitleClick(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int titleBarPressed = 0x00A1, titleBarDoubleClick = 0x00A3, onTitle = 2;
        if (message is not (titleBarPressed or titleBarDoubleClick) || wParam != onTitle) return IntPtr.Zero;
        handled = true;

        // Let Windows do its normal work first: it moves the window along and returns when the button is released.
        // If neither the mouse nor the window has moved by then, it was a click. (A double click would maximize the
        // window, so that is not passed on.)
        bool moved = false;
        if (message == titleBarPressed)
        {
            GetCursorPos(out var mouseBefore);
            var before = Desktop.PlaceOf(this);
            DefWindowProc(window, message, wParam, lParam);
            GetCursorPos(out var mouseAfter);
            var after = Desktop.PlaceOf(this);
            moved = Math.Abs(mouseAfter.X - mouseBefore.X) >= 4 || Math.Abs(mouseAfter.Y - mouseBefore.Y) >= 4 || after != before;
        }
        // Collapse once Windows has finished with this mouse press.
        if (!moved) Dispatcher.BeginInvoke(App.Collapse);
        return IntPtr.Zero;
    }

    // Closing the window only hides it; the app stays next to the clock until "Exit" is chosen there.
    // This also runs when the app ends, so the last place is remembered then too.
    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = true;
        Conceal();
    }

    // Hides the window and remembers where it was.
    public void Conceal()
    {
        RememberPlace();
        Hide();
    }

    // Shows the window with the size, position and monitor it had when it was last hidden, also after a restart.
    public void ShowInPlace()
    {
        // A window that is still maximized or minimized from before is put back correctly by Windows itself.
        if (!IsVisible && WindowState == WindowState.Normal && Settings.Current.WindowPlace is { Width: > 0, Height: > 0 } saved)
        {
            // Otherwise WPF would centre the window again when it appears for the first time.
            WindowStartupLocation = WindowStartupLocation.Manual;
            Desktop.Move(this, Placement.Fit(new(saved.Left, saved.Top, saved.Left + saved.Width, saved.Top + saved.Height), Desktop.Monitors()));
            if (saved.Maximized) WindowState = WindowState.Maximized;
        }
        bool appears = !IsVisible;
        Show();
        // Back to its former size, which can also be maximized.
        if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
        if (appears) _putAt = CurrentPlace().Place;
    }

    // Notes the window's place in the settings. If its monitor was missing and the app had to put it somewhere else, the
    // old place is kept until the user moves the window, so it returns there once the monitor is back.
    private void RememberPlace()
    {
        if (!IsVisible) return;
        var (place, maximized) = CurrentPlace();
        if (place == _putAt && maximized == Settings.Current.WindowPlace?.Maximized) return;
        Settings.Current.WindowPlace = new(place.Left, place.Top, place.Width, place.Height, maximized);
    }

    // Where the window is. For a maximized or minimized one, this is the place it goes back to.
    private (Area Place, bool Maximized) CurrentPlace() =>
        WindowState == WindowState.Normal ? (Desktop.PlaceOf(this), false) : Desktop.NormalPlaceOf(this);

    // Windows sends this message when the user stops moving or resizing the window. Remembering the place right away
    // means that it isn't lost if the app or the PC stops unexpectedly.
    private IntPtr RememberAfterMove(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int moveOrResizeEnded = 0x0232;
        if (message == moveOrResizeEnded) RememberPlace();
        return IntPtr.Zero;
    }

    // Uses the tray icon's current picture for the window and taskbar too. Windows gets the same icon as the tray, so the caller
    // must keep it until the next one is set. WPF's own "Icon" property would make a new copy at every change and release it
    // only much later, so that they pile up.
    public void SetIcon(IntPtr icon)
    {
        const int setIcon = 0x0080, small = 0, large = 1;
        IntPtr window = new WindowInteropHelper(this).EnsureHandle();
        SendMessage(window, setIcon, small, icon);
        SendMessage(window, setIcon, large, icon);
    }

    // Shows the newest look at the PC.
    public void Show(Snapshot snapshot)
    {
        _snapshot = snapshot;
        if (IsVisible) Refresh();
    }

    // Rebuilds the list from the newest look, for example after a setting changed.
    public void Refresh()
    {
        var snapshot = _snapshot;

        // Work out which rows should be visible, in order, and how to fill each one.
        var wanted = new List<(string Key, Action<Row> Fill)>();
        int position = 0;
        foreach (var s in snapshot.Sessions)
        {
            // Sessions 1 to 9 get their own digit and the tenth gets 0, in the order of the keys on the keyboard.
            position++;
            string number = position < 10 ? position.ToString() : position == 10 ? "0" : "";
            var visible = s.Agents.Where(IsShown).ToList();
            int hidden = s.Agents.Count - visible.Count;
            wanted.Add((s.SessionId, r => r.Show(s, hidden, number)));
            foreach (var a in visible) wanted.Add(($"{s.SessionId}/{a.Id}", r => r.Show(s, a)));
        }

        // Change the existing list to match, reusing rows so that selection and scroll position are kept.
        var keys = wanted.Select(w => w.Key).ToHashSet();
        for (int i = _rows.Count - 1; i >= 0; i--)
            if (!keys.Contains(_rows[i].Key)) _rows.RemoveAt(i);
        for (int i = 0; i < wanted.Count; i++)
        {
            int at = i;
            while (at < _rows.Count && _rows[at].Key != wanted[i].Key) at++;
            if (at < _rows.Count)
            {
                wanted[i].Fill(_rows[at]);
                if (at != i) _rows.Move(at, i);
            }
            else
            {
                var row = new Row(wanted[i].Key);
                wanted[i].Fill(row);
                _rows.Insert(i, row);
            }
        }

        // The alert shows the most urgent session, and says how many others there are.
        var attention = App.Attention();
        Alert.Visibility = attention.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (attention.Count > 0)
        {
            Alert.Tag = App.AlertText(attention[0]) + (attention.Count > 1 ? $"  (+{attention.Count - 1} more)" : "");
            Alert.SetResourceReference(BackgroundProperty, attention[0].State == SessionState.Stopped ? "AlertStopped" : "Alert");
            AutomationProperties.SetName(Alert, $"{Alert.Tag}. Go to it");
        }

        Empty.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Text = snapshot.Problem ?? "No Claude sessions are running. They appear here as soon as you start one.";
        ShowSummary();
    }

    // Ended agents disappear after the time chosen in the settings, unless the user wants to see all of them.
    private bool IsShown(AgentInfo a) =>
        Settings.Current.ShowAllFinished || a.IsRecent(DateTime.UtcNow, TimeSpan.FromMinutes(Settings.Current.KeepEndedMinutes));

    // Fills the bottom line: a recent message or problem if there is one, otherwise the totals.
    private void ShowSummary()
    {
        var t = _snapshot.Totals;
        int all = _snapshot.Sessions.Count;
        Summary.Text = DateTime.UtcNow < _messageUntil ? _message
            : _snapshot.Problem != null && all > 0 ? _snapshot.Problem
            : string.Join("  ·  ", new[]
            {
                Count(all, "session"),
                $"{t.Working} working",
                $"{t.NeedsYou} {(t.NeedsYou == 1 ? "needs" : "need")} you",
                t.Stopped > 0 ? $"{t.Stopped} stopped" : "",
                $"{Count(t.Agents, "agent")} running",
            }.Where(part => part != ""));
    }

    // Writes a number with its word in the singular or plural.
    private static string Count(int n, string word) => n == 1 ? $"1 {word}" : $"{n} {word}s";

    // Shows the processor and memory use. A number without a text is hidden.
    public void ShowUsage((string? Text, Brush? Colour) cpu, (string? Text, Brush? Colour) memory)
    {
        Theme.ShowNumber(Cpu, CpuValue, cpu);
        Theme.ShowNumber(Memory, MemoryValue, memory);
    }

    // Shows which sounds are on, or hides the button if there is no plugin that makes sounds.
    public void ShowSound(SoundMode? mode) => Theme.ShowSound(Sound, mode);

    // Shows a message in the bottom line for a few seconds.
    public void Say(string message)
    {
        _message = message;
        _messageUntil = DateTime.UtcNow.AddSeconds(8);
        ShowSummary();
    }

    // A click on a row goes to its session; for an agent, that is the session it belongs to.
    private void RowClicked(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: Row row }) App.GoTo(row.Session);
    }

    // The orange or red button above the list.
    private void AlertClicked(object sender, RoutedEventArgs e) => App.GoToWaiting();

    private void NewSessionClicked(object sender, RoutedEventArgs e) => ChooseFolderForNewSession();

    // Opens a menu with the seven folders used last and the default folder. Choosing one starts Claude there in a new
    // terminal window.
    private async void ChooseFolderForNewSession()
    {
        // Checking whether the folders still exist can take a while for network drives, so it runs separately.
        // One more is asked for, because the default folder is usually among them and is listed only once.
        string normal = Settings.Current.DefaultFolder;
        var recent = await Task.Run(() => SessionStarter.RecentFolders(ClaudeReader.DefaultFolder, most: 8));
        OpenMenu(NewSession, recent.Where(f => !f.Equals(normal, StringComparison.OrdinalIgnoreCase)).Take(7)
            .Select(folder => MenuEntry(folder, "", () => App.StartSession(folder)))
            // The default folder is set apart by a slightly greyer text.
            .Append(MenuEntry("", $"{normal}  (default)", () => App.StartSession(normal))));
    }

    private void ReopenClicked(object sender, RoutedEventArgs e) => ChooseSessionToReopen();

    // Opens a menu with the seven sessions closed last. Choosing one opens it again in a new terminal window.
    private async void ChooseSessionToReopen()
    {
        var running = App.RunningSessions();
        // Finding the titles means reading the end of several logs, so it runs separately.
        var closed = await Task.Run(() => SessionStarter.ClosedSessions(ClaudeReader.DefaultFolder, running, most: 7));
        if (closed.Count == 0) Say("No closed sessions were found that can be reopened.");
        else OpenMenu(Reopen, closed.Select(s => MenuEntry(s.Name, $"{s.Folder}  ·  {Row.Ago(DateTime.UtcNow - s.ClosedUtc)} ago", () => App.StartSession(s.Folder, s))));
    }

    // Shows a menu above one of the text buttons in the bottom line.
    private static void OpenMenu(Button button, IEnumerable<MenuItem> entries)
    {
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Top, ItemsSource = entries.ToList() };
        menu.IsOpen = true;
    }

    // Makes a menu entry of a main text and a greyer detail; either can be empty.
    // The text goes into its own element, because a menu would swallow the first "_" of a folder name.
    private static MenuItem MenuEntry(string text, string detail, Action chosen)
    {
        string gap = text != "" && detail != "" ? "    " : "";
        var grey = new Run(gap + detail);
        grey.SetResourceReference(TextElement.ForegroundProperty, "Muted");
        var item = new MenuItem { Header = new TextBlock { Inlines = { new Run(text), grey } } };
        AutomationProperties.SetName(item, text + gap + detail);
        item.Click += (_, _) => chosen();
        return item;
    }

    // Lets the user choose the default folder in the normal Windows dialog.
    private void DefaultFolderClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose the default folder for new Claude sessions", InitialDirectory = Settings.Current.DefaultFolder };
        if (dialog.ShowDialog(this) == true) Settings.Current.DefaultFolder = dialog.FolderName;
    }

    // The project's page on GitHub, which the version number in the settings opens.
    private const string ProjectPage = "https://github.com/avatorl/ClaudeSessionMonitor";

    // Opens the project's page in the user's normal browser.
    private async void VersionClicked(object sender, RoutedEventArgs e)
    {
        // WARNING: hands a text to Windows to open, which could start any program if the text were harmful. It is therefore
        // always the fixed web address above. The app itself sends nothing over the network; the browser loads the page.
        // Starting a browser can take a moment, so it runs separately and the window keeps responding.
        try
        {
            await Task.Run(() =>
            {
                using var browser = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ProjectPage) { UseShellExecute = true });
            });
        }
        // Windows knows no browser, or could not start it.
        catch (Exception problem) when (problem is Win32Exception or System.IO.FileNotFoundException)
        {
            Say($"Your browser could not be opened. Please go to {ProjectPage} yourself. (Details: {problem.Message})");
        }
    }

    // Keyboard control while this window is in use.
    private void KeyPressed(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        int number = e.Key switch
        {
            >= Key.D0 and <= Key.D9 => e.Key - Key.D0,
            >= Key.NumPad0 and <= Key.NumPad9 => e.Key - Key.NumPad0,
            _ => -1,
        };

        // Ctrl with +, - or 0: larger, smaller or normal text.
        if (ctrl && (e.Key is Key.OemPlus or Key.Add)) Settings.Current.FontSize++;
        else if (ctrl && (e.Key is Key.OemMinus or Key.Subtract)) Settings.Current.FontSize--;
        else if (ctrl && number == 0) Settings.Current.FontSize = Settings.NormalFont;
        // A digit alone: go to that session; 0 means the tenth.
        else if (number >= 0 && Keyboard.Modifiers == ModifierKeys.None)
        {
            int index = number == 0 ? 9 : number - 1;
            if (index < _snapshot.Sessions.Count) App.GoTo(_snapshot.Sessions[index]);
            else Say($"There is no session number {index + 1}.");
        }
        // Esc: close the settings if they are open, otherwise collapse.
        else if (e.Key == Key.Escape)
        {
            if (SettingsPanel.IsVisible) ToggleSettings();
            else App.Collapse();
        }
        else if (e.Key == Key.Enter && List.IsKeyboardFocusWithin && List.SelectedItem is Row row) App.GoTo(row.Session);
        // A: go to the session that needs approval or an answer, or that was stopped by an error.
        else if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.None) App.GoToWaiting();
        // N: start a new session.
        else if (e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.None) ChooseFolderForNewSession();
        // R: reopen a closed session.
        else if (e.Key == Key.R && Keyboard.Modifiers == ModifierKeys.None) ChooseSessionToReopen();
        else return;
        e.Handled = true;
    }

    // Puts the keyboard in the list, so that number keys and arrows work at once.
    public void FocusList() => List.Focus();

    // Opens or closes the settings panel. Closing it gives the keyboard back to the list.
    private void ToggleSettings()
    {
        SettingsPanel.Visibility = SettingsPanel.IsVisible ? Visibility.Collapsed : Visibility.Visible;
        if (SettingsPanel.IsVisible) Settings.Current.CheckStartWithWindows();
        else FocusList();
    }

    // The buttons in the title bar.
    private void SoundClicked(object sender, RoutedEventArgs e) => App.SwitchSound();
    private void SettingsClicked(object sender, RoutedEventArgs e) => ToggleSettings();
    private void CollapseClicked(object sender, RoutedEventArgs e) => App.Collapse();
    private void HideClicked(object sender, RoutedEventArgs e) => Conceal();

    // The choice buttons carry the name of the setting's value in their Tag.
    private void ThemeChosen(object sender, RoutedEventArgs e) =>
        Settings.Current.Theme = Enum.Parse<ThemeChoice>((string)((RadioButton)sender).Tag);

    private void ShortcutChosen(object sender, RoutedEventArgs e) =>
        Settings.Current.Shortcut = Enum.Parse<ShortcutChoice>((string)((RadioButton)sender).Tag);

    // A window without a standard title bar would cover the taskbar when maximized. Windows asks for the maximized
    // size with this message; answer with the part of the monitor that is not taken by the taskbar.
    private static IntPtr MaximizeInsideTaskbar(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int askSizeLimits = 0x0024;
        if (message != askSizeLimits) return IntPtr.Zero;
        var screen = System.Windows.Forms.Screen.FromHandle(window);
        var limits = Marshal.PtrToStructure<SizeLimits>(lParam);
        limits.MaxX = screen.WorkingArea.Left - screen.Bounds.Left;
        limits.MaxY = screen.WorkingArea.Top - screen.Bounds.Top;
        limits.MaxWidth = screen.WorkingArea.Width;
        limits.MaxHeight = screen.WorkingArea.Height;
        Marshal.StructureToPtr(limits, lParam, false);
        return IntPtr.Zero;
    }

    // The part of Windows' answer form (MINMAXINFO) up to the fields filled in above.
    [StructLayout(LayoutKind.Sequential)]
    private struct SizeLimits { public int Reserved1, Reserved2, MaxWidth, MaxHeight, MaxX, MaxY; }

    // Declarations of the Windows functions used for the icon and the click on the title bar.
    private record struct Point(int X, int Y);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")] private static extern IntPtr DefWindowProc(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
}
