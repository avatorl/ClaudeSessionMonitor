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
using VitalSignsStrip.Core;
using Microsoft.Win32;

namespace VitalSignsStrip;

// The full window: its title bar, the sessions, the processes, the settings page, and the frame around the other two views.
public partial class MainWindow : Window
{
    private readonly ObservableCollection<Row> _rows = [];
    private Snapshot _snapshot = Snapshot.Empty;
    private string _message = "";
    private Moment _messageUntil;
    // Where the app itself put the window. While it is still there, the user has not moved it.
    private Area? _putAt;
    // Set when the monitors changed while the window was open: Windows may have moved it, so its place is not the user's choice.
    private bool _movedByWindows;

    // The one program that is expanded into its processes, or none.
    private string? _open;
    // What was there at the latest look, if a look came after the values that are listed.
    private IReadOnlySet<ProcessKey>? _alive;
    private readonly ProcessDetails _details = new();
    private readonly ProcessIcons _icons = new();
    // The window a click on a name went to last, so that the next click goes to the program's next window.
    private IntPtr _lastShown;

    // The process list, and what it is sorted by: processor use (the normal order), memory use or name.
    private readonly ObservableCollection<ProcessRow> _processes = [];
    private List<ProcessUse> _lastProcesses = [];
    private enum Order { Cpu, Memory, Gpu, GpuMemory, Name }
    private Order _order = Order.Cpu;
    // The order in use: that of the processor while the chosen column has no room in the window.
    private Order Sorting => _order == Order.Gpu && !_gpuCharts || _order == Order.GpuMemory && !_gpuMemoryCharts ? Order.Cpu : _order;
    private bool _showsProcesses;
    // Compares names as a person would: capitals don't matter, and process 900 comes before process 1000.
    private static readonly StringComparer ByWords = StringComparer.Create(System.Globalization.CultureInfo.CurrentCulture,
        System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.NumericOrdering);
    // When the values in the list were taken, and when the camera button was pressed. It releases itself after a minute;
    // the hourglass stays as it is until the user changes it.
    private Moment _refreshed, _pressedAt;
    // Whether the hourglass was pressed before the camera took over, so that it comes back afterwards.
    private bool _slowBeforePause;
    // Whether the values shown are those of one second, as in the first 10 seconds.
    private bool _quickValues;
    // The processor and memory use of the whole PC that belongs to the values, in percent.
    private int? _totalCpu, _totalMemory;
    private GpuTotals? _totalGpu;
    // How fast the processor runs. Empty until the first result.
    private CpuSpeed? _speed;
    // The memory of the whole PC, in bytes.
    private static long PcMemory => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
    // The line for the use that belongs to no process.
    private const string Unowned = "OTHER: NOT TIED TO A PROCESS";
    private static readonly TimeSpan LongestPress = TimeSpan.FromSeconds(60);

    // Prepares the window: the list, the settings panel, and the reactions to messages from Windows.
    public MainWindow()
    {
        InitializeComponent();
        ShowWays();
        ((FrameworkElement)Bottom.Parent).SizeChanged += BottomSizeChanged;
        // What fits in the title bar changes with the width of the window, with the text size and with the sound button.
        HeadingRoom.SizeChanged += (_, e) => { if (e.WidthChanged) ShowHeading(); };
        Heading.SizeChanged += (_, _) => ShowHeading();
        Sound.IsVisibleChanged += (_, _) => ShowHeading();
        List.ItemsSource = _rows;
        ProcessList.ItemsSource = _processes;
        Skills.Say = Say;
        Skills.KindChanged = () => { ShowHeading(); ShowSummary(); };
        // Folders that a program made up for a session without one are left out.
        Skills.OpenFolders = () => _snapshot.Sessions.Where(s => s.FolderLabel == s.Folder && s.Folder != "").Select(s => (s.Folder, s.Name)).ToList();
        Skills.CountCalls = Statistics.CallsAsync;
        Statistics.RunningNames = () => _snapshot.Sessions.GroupBy(s => s.SessionId).ToDictionary(g => g.Key, g => g.First().Name);
        SettingsPanel.DataContext = Settings.Current;
        ShowFilter();
        ShowAssistant();
        ShowMyApps();
        // Another assistant shows at once in the settings and in the tooltips of the pie charts.
        Settings.Current.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Settings.Assistant)) ShowAssistant();
        };
        // The columns for the graphics processor come and go at once; their first values follow at the next result.
        Settings.Current.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(Settings.ShowGpu)) return;
            if (_order is Order.Gpu or Order.GpuMemory) _order = Order.Cpu;
            if (!Settings.Current.ShowGpu) ShowGpuPies(null);
            ShowFilter();
            if (!ShowsProcesses) return;
            FitColumns();
            Render();
        };
        // The button for the user's own apps comes, goes or follows another folder at once.
        Settings.Current.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(Settings.MyAppsFolder)) return;
            ShowMyApps();
            if (!ShowsProcesses) return;
            FitColumns();
            Render();
        };
        // New limits for small processes show at once in the texts and lines; which programs are listed follows at the next look.
        Settings.Current.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not (nameof(Settings.ListCpuPercent) or nameof(Settings.ListMemoryMb))) return;
            ShowFilter();
            if (ShowsProcesses) Render();
        };
        // The version comes from the project file, through the app itself.
        VersionLink.Content = $"Version {typeof(App).Assembly.GetName().Version?.ToString(3)}";
        // Press the choice buttons that match the saved settings.
        ShowChoices();
        // The settings file can be busy at the start and then be read later.
        Settings.Current.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Settings.Theme) or nameof(Settings.Shortcut)) ShowChoices();
        };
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

    // Presses the choice buttons in the settings that match what is chosen.
    private void ShowChoices()
    {
        foreach (RadioButton b in ThemeChoices.Children) b.IsChecked = (string)b.Tag == Settings.Current.Theme.ToString();
        foreach (RadioButton b in ShortcutChoices.Children) b.IsChecked = (string)b.Tag == Settings.Current.Shortcut.ToString();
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

    // The window has no close button, but Windows can still ask it to close, with Alt+F4 or from the taskbar. That collapses it
    // to the strip, like every other way; only "Exit" next to the clock ends the app.
    // This also runs when the app ends, so the last place is remembered then too. The strip comes a moment later and not
    // right here, because an app that is ending never gets to that and so doesn't show it once more.
    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = true;
        Conceal();
        Dispatcher.BeginInvoke(App.Collapse);
    }

    // Says what the collapse button does: without the strip, only the icon next to the clock is left.
    public void ShowCollapseTip()
    {
        bool hidden = Settings.Current.HideStrip;
        CollapseButton.ToolTip = hidden ? "Hide the window (Esc). The icon next to the clock opens it again." : "Collapse to a strip (Esc)";
        System.Windows.Automation.AutomationProperties.SetName(CollapseButton, hidden ? "Hide the window" : "Collapse to strip");
    }

    // Hides the window and remembers where it was.
    public void Conceal()
    {
        LetListRun();
        RememberPlace();
        Hide();
    }

    // Builds the window and its process list once, unseen, while the app sits there as the strip. Without this the first
    // click on the strip waits a second or more for Windows and WPF to get the window ready.
    public void Prepare()
    {
        if (IsVisible) return;
        var window = new System.Windows.Interop.WindowInteropHelper(this).EnsureHandle();
        // "Cloaked" is a window that is open as far as the program knows, but that Windows does not draw on the screen.
        Cloak(window, true);
        ShowActivated = false;
        try
        {
            ShowsProcesses = true;
            // One made-up line, so that the parts of a row are built too.
            ShowProcesses([new("…", 1, 0, 0, 0, [new(0, 0)])]);
            ShowInPlace();
            UpdateLayout();
            // Waits until it has been drawn. Clicks and keys are not handled meanwhile: they come after this in line.
            Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);
        }
        finally
        {
            // Not Conceal: the user never saw this window, so its place must not be noted.
            Hide();
            ShowsProcesses = false;
            ShowActivated = true;
            Cloak(window, false);
        }
    }

    // Keeps a window out of sight although it counts as shown, or ends that. Windows calls this cloaking.
    private static void Cloak(IntPtr window, bool cloaked)
    {
        int value = cloaked ? 1 : 0;
        _ = DwmSetWindowAttribute(window, 13 /* cloak */, ref value, sizeof(int));
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    // Shows the window with the size, position and monitor it had when it was last hidden, also after a restart.
    public void ShowInPlace()
    {
        Area? target = null;
        // A window that is still maximized or minimized from before is put back correctly by Windows itself.
        if (!IsVisible && WindowState == WindowState.Normal && Settings.Current.WindowPlace is { Width: > 0, Height: > 0 } saved)
        {
            // Otherwise WPF would centre the window again when it appears for the first time.
            WindowStartupLocation = WindowStartupLocation.Manual;
            Desktop.Move(this, Placement.Fit(new(saved.Left, saved.Top, saved.Left + saved.Width, saved.Top + saved.Height), Desktop.Monitors()));
            if (saved.Maximized) WindowState = WindowState.Maximized;
            else target = Desktop.PlaceOf(this);
        }
        bool appears = !IsVisible;
        Show();
        // Back to its former size, which can also be maximized.
        if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
        // The first time after a monitor was disconnected and connected again, showing the window can move it to another
        // monitor, although it was put in the right place just before. So the place is checked again once it is there, and
        // once more when Windows and WPF have finished with it.
        if (appears && target is { } wanted)
        {
            PutBack(wanted);
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () => PutBack(wanted));
        }
        if (appears) (_putAt, _movedByWindows) = (target ?? CurrentPlace().Place, false);
    }

    // Moves the shown window to where it belongs, unless it is already there, or hidden or maximized by now.
    private void PutBack(Area wanted)
    {
        if (IsVisible && WindowState == WindowState.Normal && Desktop.PlaceOf(this) != wanted) Desktop.Move(this, wanted);
    }

    // Notes the window's place in the settings. If its monitor was missing and the app had to put it somewhere else, the
    // old place is kept until the user moves the window, so it returns there once the monitor is back.
    private void RememberPlace()
    {
        if (!IsVisible || _movedByWindows) return;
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
        // Sent when a monitor is disconnected or connected, or its resolution changes. Without this, closing the window
        // afterwards would save the place Windows moved it to, and it would not return to its monitor.
        const int displayChanged = 0x007E;
        if (message == displayChanged) _movedByWindows = true;
        // The user moved or resized the window, so this place is wanted again.
        if (message == moveOrResizeEnded)
        {
            _movedByWindows = false;
            RememberPlace();
        }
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

    // Whether the window shows the processes instead of the sessions.
    public bool ShowsProcesses
    {
        get => _showsProcesses;
        set
        {
            _showsProcesses = value;
            var sessions = value ? Visibility.Collapsed : Visibility.Visible;
            List.Visibility = NewSession.Visibility = Reopen.Visibility = sessions;
            Processes.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            ShowWays();
            LetListRun();
            // It also always opens with only the programs that use much.
            All.IsChecked = false;
            Windowed.IsChecked = false;
            Mine.IsChecked = false;
            ShowFilter();
            (_totalCpu, _totalMemory) = (null, null);
            // The list always opens slowed, with the hourglass pressed.
            Snail.IsChecked = value;
            // The columns of the process list need more room than the session list.
            FitMinimumWidth();
            // The old numbers would be out of date, so the list starts empty.
            _processes.Clear();
            _lastProcesses = [];
            // The list always opens with every program as one line.
            _open = null;
            _details.Clear();
            Search.Text = "";
            _refreshed = default;
            if (value)
            {
                // Empty until the first values are there, also the pies, which would show those of last time.
                ShowPies(null, null);
                ShowProcesses([], sortOnly: true);
            }
            Refresh();
        }
    }

    private bool _showsStatistics;

    // Whether the window shows the statistics instead of the sessions. Set it only while the processes are not shown, or to
    // false; "ShowsProcesses" then decides what comes back.
    public bool ShowsStatistics
    {
        get => _showsStatistics;
        set
        {
            if (_showsStatistics == value) return;
            _showsStatistics = value;
            Statistics.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            ShowWays();
            if (ShowsProcesses) return;
            var sessions = value ? Visibility.Collapsed : Visibility.Visible;
            List.Visibility = NewSession.Visibility = Reopen.Visibility = sessions;
            Refresh();
        }
    }

    private bool _showsSkills;

    // The same for the skills.
    public bool ShowsSkills
    {
        get => _showsSkills;
        set
        {
            if (_showsSkills == value) return;
            _showsSkills = value;
            Skills.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            ShowWays();
            if (ShowsProcesses) return;
            var sessions = value ? Visibility.Collapsed : Visibility.Visible;
            List.Visibility = NewSession.Visibility = Reopen.Visibility = sessions;
            Refresh();
        }
    }

    private bool _showsSettings;

    // Whether the settings fill the window. The view behind them stays as it is and comes back when they are closed. Opening
    // any view closes them.
    public bool ShowsSettings
    {
        get => _showsSettings;
        set
        {
            if (_showsSettings == value) return;
            _showsSettings = value;
            // These two start anew whenever they appear, but not when they were only behind the settings.
            Skills.IsCovered = Statistics.IsCovered = true;
            Views.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            Skills.IsCovered = Statistics.IsCovered = value;
            SettingsPanel.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            Gear.Tag = value ? "Open" : null;
            Gear.ToolTip = value ? "Close the settings (Esc)" : "Settings";
            if (value) { SettingsPanel.ScrollToTop(); Settings.Current.CheckStartWithWindows(); }
            ShowWays();
            ShowSummary();
        }
    }

    // Whether another view than the sessions is shown.
    private bool ShowsOther => ShowsProcesses || ShowsStatistics || ShowsSkills;

    // Whether the list of sessions can be seen.
    public bool ShowsSessions => IsVisible && WindowState != WindowState.Minimized && !ShowsOther && !ShowsSettings;

    // Shows the newest look at the processes, the biggest first. Rows are reused so that scrolling stays put.
    public void ShowProcesses(List<ProcessUse> processes, bool sortOnly = false, bool quick = false, Moment? taken = null, int seconds = 1)
    {
        // A list that is still empty takes the first values even while paused, so that there is something to look at.
        if (!ShowsProcesses || (Paused && _processes.Count > 0)) return;
        _lastProcesses = processes;
        // New values only hold processes that are there.
        if (!sortOnly) _alive = null;
        // Sorting by another column shows the same values again, so their age stays.
        if (!sortOnly)
        {
            (_refreshed, _quickValues) = (taken ?? Moment.Now, quick);
            // Says above the processor column how long the values are an average of.
            CpuSpan.Text = $"{seconds}s avg";
        }
        Render();
    }

    // Draws the lines from the newest values: all programs, or those that use much and one line for the rest.
    private void Render()
    {
        long total = PcMemory;
        var rows = _lastProcesses.Where(p => All.IsChecked == true || p.Listed).ToList();
        var others = _lastProcesses.Except(rows).ToList();
        if (others.Count > 0)
            rows.Add(new ProcessUse(ProcessMeter.Others, others.Sum(p => p.Count), others.Any(p => p.Cpu != null) ? others.Sum(p => p.Cpu ?? 0) : null,
                others.Any(p => p.Memory != null) ? others.Sum(p => p.Memory ?? 0) : null, 0, []).WithGpu(others.SelectMany(p => p.Parts)));

        // What the pies count but no program does, gets a line of its own, so that the lines add up to the slices. It is
        // never below zero: the two are not measured at exactly the same moment.
        if (_lastProcesses.Count > 0)
        {
            double? restCpu = _totalCpu is { } busy && rows.Any(p => p.Cpu != null) ? Math.Max(0, busy - rows.Sum(p => p.Cpu ?? 0)) : null;
            long? restMemory = _totalMemory is { } used ? Math.Max(0, (long)(used / 100.0 * total) - rows.Sum(p => p.Memory ?? 0)) : null;
            if (restCpu != null || restMemory != null) rows.Add(new(Unowned, 1, restCpu, restMemory, 0, []));
        }

        // The part of each slice that belongs to the grey lines is drawn over it in light grey, at its end.
        var grey = rows.Where(p => p.Processes.Count == 0).ToList();
        CpuOther.Data = Wedge((_totalCpu ?? 0) - Math.Min(grey.Sum(p => p.Cpu ?? 0), _totalCpu ?? 0), _totalCpu ?? 0);
        MemoryOther.Data = Wedge((_totalMemory ?? 0) - Math.Min(grey.Sum(p => p.Memory ?? 0) * 100.0 / total, _totalMemory ?? 0), _totalMemory ?? 0);
        // With the window button pressed, only programs with a window are listed, however little they use. The grey lines
        // are no programs, so they are left out.
        if (Windowed.IsChecked == true)
        {
            var owners = AppWindows.List().Select(w => w.ProcessId).ToHashSet();
            rows = _lastProcesses.Where(p => p.Processes.Any(one => owners.Contains(one.Id))).ToList();
        }
        // The same for the button of the user's own apps; with both pressed, a program has to be both.
        if (Mine.IsChecked == true)
            rows = MyApps.Of(Windowed.IsChecked == true ? rows : _lastProcesses, Settings.Current.MyAppsFolder, _details.FileOf);
        // While something is searched for, every program with that text in its name is listed, however little it uses,
        // and the grey lines are left out, because they are no programs. The pies stay those of the whole PC.
        if (Sought.Length > 0) {
            // Both the file's name and the full name are searched, so the full names of all programs are needed.
            LoadIcons(_lastProcesses);
            rows = (Windowed.IsChecked == true || Mine.IsChecked == true ? rows : _lastProcesses).Where(p => p.Name.Contains(Sought, StringComparison.OrdinalIgnoreCase)
                || Shown(p.Name).Contains(Sought, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        // While the list is filtered, only what it shows is added up; otherwise every program is in one of its lines.
        bool filtered = Narrowed() != null;
        var sum = ProcessTotal.Of(rows, filtered ? rows : _lastProcesses);
        ShowTotal(sum);
        ShowPieRings(filtered ? sum : null);
        ShowRows(rows);
        // The full names of the starters are needed too, for their column or the tooltip of a name.
        var starters = rows.SelectMany(p => p.Parts).Select(part => part.Starters.FirstOrDefault()?.Name).ToHashSet();
        LoadIcons(rows.Concat(_lastProcesses.Where(p => starters.Contains(p.Name))).Distinct().ToList());
        ShowFrozen();
    }

    // Fills the line below the list that adds it up. It is there as soon as there are values.
    private void ShowTotal(ProcessTotal sum)
    {
        TotalRow.Visibility = _lastProcesses.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TotalCpu.Text = ProcessRow.Percent(sum.Cpu);
        TotalMemory.Text = ProcessRow.Megabytes(sum.Memory);
        TotalGpu.Text = ProcessRow.Percent(sum.Gpu);
        TotalGpuMemory.Text = ProcessRow.Megabytes(sum.GpuMemory);
        TotalMemoryShare.Text = ProcessTotal.Share(sum.Memory, PcMemory);
        TotalGpuMemoryShare.Text = ProcessTotal.Share(sum.GpuMemory, _totalGpu?.MemoryTotal);
        TotalRow.ToolTip = "The sum of all rows in the table, also those you have to scroll to. The percentage tells how much of all the RAM in this PC that is." + (Settings.Current.ShowGpu
            ? " For the GPU, its busiest part counts, as in the pie, so the total can be less than the sum of the rows." : "")
            + (_gpuMemoryCharts ? " Programs share GPU RAM, and each row counts the shared part, so its total can be higher than the pie." : "");
        AutomationProperties.SetName(TotalName, $"Total of the rows: processor {TotalCpu.Text} percent, memory {TotalMemory.Text} megabytes, {TotalMemoryShare.Text} of all memory");
    }

    // What a program is called on screen: its full name if its file has one, followed by the file's name if another
    // program has the same full name, and otherwise the file's name.
    private string Shown(string name)
    {
        if (_icons.FullNameOf(name) is not { } full) return name;
        return _lastProcesses.Any(p => p.Name != name && _icons.FullNameOf(p.Name) == full) ? $"{full} ({name})" : full;
    }

    // Draws the lines again once the icons and full names of new programs have been read.
    private async void LoadIcons(List<ProcessUse> rows)
    {
        if (await _icons.Load(rows.Where(p => p.Processes.Count > 0)) && ShowsProcesses) Render();
    }

    // The text in the search field, without spaces around it.
    private string Sought => Search.Text.Trim();

    // What the search field and the two buttons limit the list to, in words that can follow "only", such as "programs with a
    // window". Null while the list is not filtered.
    private string? Narrowed()
    {
        bool mine = Mine.IsChecked == true, windowed = Windowed.IsChecked == true;
        if (!mine && !windowed && Sought.Length == 0) return null;
        List<string> with = [];
        if (windowed) with.Add("a window");
        if (Sought.Length > 0) with.Add($"\"{Sought}\" in the name");
        return (mine ? "your own apps" : "programs") + (with.Count > 0 ? " with " + string.Join(" and ", with) : "");
    }

    // A letter was typed in the search field, or it was emptied: shows its hint or its cross, and lists what matches.
    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearSearch.Visibility = Search.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (ShowsProcesses) Render();
    }

    // The cross in the search field: shows the whole list again.
    private void ClearSearchClicked(object sender, RoutedEventArgs e)
    {
        // The button goes away with the text, so the keyboard returns to the field.
        if (ClearSearch.IsKeyboardFocused) Search.Focus();
        Search.Text = "";
    }

    // Fills the lines of the process list and the headings above them, whose arrow shows the order.
    private void ShowRows(List<ProcessUse> processes)
    {
        ByName.Content = Sorting == Order.Name ? "Process ▲" : "Process";
        ByCpu.Content = Sorting == Order.Cpu ? "CPU, % ▼" : "CPU, %";
        ByMemory.Content = Sorting == Order.Memory ? "RAM, MB ▼" : "RAM, MB";
        ByGpu.Content = Sorting == Order.Gpu ? "GPU, % ▼" : "GPU, %";
        ByGpuMemory.Content = Sorting == Order.GpuMemory ? "GPU RAM, MB ▼" : "GPU RAM, MB";
        var wanted = Sorted(processes).ToList();

        // The busiest program fills its bar. Below 20% the bars stay short, so that a quiet PC doesn't look busy.
        double fullBar = Math.Max(20, wanted.Max(p => p.Cpu) ?? 0);
        // The program with the most memory fills its memory bar. (At least 1 byte, so as never to divide by nothing.)
        double fullMemory = Math.Max(1, wanted.Max(p => p.Memory) ?? 0);
        // The same two rules for the graphics processor.
        double fullGpu = Math.Max(20, wanted.Max(p => p.Gpu) ?? 0), fullGpuMemory = Math.Max(1, wanted.Max(p => p.GpuMemory) ?? 0);
        // The dashed line stands where a bar of 20% ends: at the end of a full bar, or further left while something uses
        // more. A bar starts 70 from the left of its column and is at most 90 long (MainWindow.xaml, ProcessRow.cs).
        _marked = wanted.Any(p => p.Cpu != null);
        CpuSpan.Visibility = _marked ? Visibility.Visible : Visibility.Hidden;
        ShowMark();
        double mark = 70 + 90 * 20 / fullBar;
        Canvas.SetLeft(Mark, mark);
        MarkLabel.Margin = new(mark - 14, 0, 0, 0);
        // The expanded program's processes follow its own line. They are not part of what fills the bars or adds up.
        int open = wanted.FindIndex(p => p.Name == _open && p.Count > 1 && p.Parts.Count > 0);
        if (open >= 0) wanted.InsertRange(open + 1, PartLines(wanted[open]));
        // As many lines as there are to list; only the end of the list grows or shrinks. If the line with the keyboard goes,
        // the last one gets it.
        int focused = Keyboard.FocusedElement is ProcessLine { DataContext: ProcessRow row } ? _processes.IndexOf(row) : -1;
        while (_processes.Count > wanted.Count) _processes.RemoveAt(_processes.Count - 1);
        while (_processes.Count < wanted.Count) _processes.Add(new ProcessRow());
        var sessions = SessionNames();
        for (int i = 0; i < wanted.Count; i++) _processes[i].Show(wanted[i], fullBar, fullMemory, fullGpu, fullGpuMemory, i == open,
            wanted[i] is { Label: null, Processes.Count: > 0 } program ? _icons.Of(program.Name) : null, All.IsChecked == true,
            wanted[i] is { Label: null, Processes.Count: > 0 } named && Shown(named.Name) is var full && full != named.Name ? full : null,
            Starters.Of(wanted[i].Name, wanted[i].Parts, sessions, Shown), _files, _starters);
        if (focused >= _processes.Count) FocusLine(_processes.Count - 1);
        ShowSummary();
    }

    // The names of the Claude sessions by process number, to recognise them and what they started.
    private Dictionary<long, string> SessionNames() =>
        _snapshot.Sessions.GroupBy(s => (long)s.Pid).ToDictionary(same => same.Key, same => same.First().Name);

    // One line for each process of the expanded program, in the same order as the programs: the Claude session it is, what
    // it is, the title of its window if it has one, and its process number.
    private IEnumerable<ProcessUse> PartLines(ProcessUse program)
    {
        var windows = AppWindows.List().ToLookup(w => w.ProcessId, w => w.Title);
        var kinds = program.Parts.Select(part => _details.Kind(part.Key)).ToList();
        var sessions = SessionNames();
        bool claude = program.Name.Equals("claude", StringComparison.OrdinalIgnoreCase);
        // The one without a kind, among others that have one, is the program's main process.
        bool marked = kinds.Any(kind => kind != null);
        var lines = program.Parts.Select((part, i) =>
        {
            var titles = windows[part.Key.Id].ToList();
            // A Claude process is a session itself, or a helper that one of them started.
            string? session = sessions.GetValueOrDefault(part.Key.Id);
            if (session == null && claude && part.Starters.FirstOrDefault(s => sessions.ContainsKey(s.Id)) is { } starter)
                session = $"Started by {sessions[starter.Id]}";
            string label = string.Join("  ·  ", new[]
            {
                session,
                kinds[i] ?? (marked && session == null ? "Main process" : null),
                titles.Count == 1 ? titles[0] : titles.Count > 1 ? $"{titles.Count} windows" : null,
                $"PID {part.Key.Id}",
            }.Where(text => text != null));
            return new ProcessUse(program.Name, 1, part.Cpu, part.Memory, part.Hung ? 1 : 0, [part.Key]) { Label = label, Parts = [part] }.WithGpu([part]);
        }).ToList();
        // While only the busy programs are listed, the processes that use next to nothing share one line at the end, so
        // that the lines still add up to the program's. One that does not respond always has its own line; a single small one
        // goes into the shared line too.
        var small = lines.Where(p => p.Hung == 0 && ProcessMeter.IsSmall(p.Cpu, p.Memory, p.Gpu)).ToList();
        if (All.IsChecked == true || small.Count == 0) return Sorted(lines);
        var together = new ProcessUse(program.Name, small.Count, small.Sum(p => p.Cpu ?? 0), small.Sum(p => p.Memory ?? 0), 0, [])
            { Label = $"SMALL PROCESSES  ({small.Count})", Combined = true }.WithGpu(small.SelectMany(p => p.Parts));
        return Sorted(lines.Except(small)).Append(together);
    }

    // Puts programs, or the processes of one program, in the chosen order: the biggest numbers first, or names from A to Z.
    // By name, the grey lines stay at the end, because they are no programs.
    private IEnumerable<ProcessUse> Sorted(IEnumerable<ProcessUse> lines) => Sorting switch
    {
        Order.Cpu => lines.OrderByDescending(p => p.Cpu).ThenByDescending(p => p.Memory),
        Order.Memory => lines.OrderByDescending(p => p.Memory).ThenByDescending(p => p.Cpu),
        Order.Gpu => lines.OrderByDescending(p => p.Gpu).ThenByDescending(p => p.GpuMemory),
        Order.GpuMemory => lines.OrderByDescending(p => p.GpuMemory).ThenByDescending(p => p.Gpu),
        _ => lines.OrderBy(p => p.Processes.Count == 0).ThenBy(p => p.Label ?? Shown(p.Name), ByWords),
    };

    // The arrow expands one program and closes the one that was open before.
    private void ArrowClicked(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ProcessRow { Arrow.Length: > 0, Use: { } use } }) return;
        _open = _open == use.Name ? null : use.Name;
        Render();
        e.Handled = true;
    }

    // The process list with the keyboard: up and down (also a page, or to the start or end), right and left to expand and
    // close a program, and Enter to show its window.
    private void ProcessKeyPressed(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is not ProcessLine { DataContext: ProcessRow { Use: { } use } row } line) return;
        int at = _processes.IndexOf(row), page = Math.Max(1, (int)(ProcessList.ActualHeight / Math.Max(1, line.ActualHeight)) - 1);
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.Key == Key.Down) FocusLine(at + 1);
        else if (e.Key == Key.Up) FocusLine(at - 1);
        else if (e.Key == Key.PageDown) FocusLine(at + page);
        else if (e.Key == Key.PageUp) FocusLine(at - page);
        else if (e.Key == Key.Home) FocusLine(0);
        else if (e.Key == Key.End) FocusLine(_processes.Count - 1);
        else if (e.Key == Key.Enter) ShowWindowOf(row);
        else if (e.Key == Key.Right)
        {
            if (row.Arrow.Length > 0 && _open != use.Name)
            {
                _open = use.Name;
                Render();
            }
        }
        // Also from one of the processes of the expanded program, back to the program's own line.
        else if (e.Key == Key.Left)
        {
            if (_open == use.Name)
            {
                int program = _processes.ToList().FindIndex(r => r.Use?.Name == use.Name && !r.IsPart);
                _open = null;
                Render();
                FocusLine(program);
            }
        }
        else return;
        e.Handled = true;
    }

    // The menu key, or Shift+F10, offers for the line with the keyboard what a right click offers. The mouse gets here too, but
    // with a place inside the line, and has its own method (ProcessRightClicked).
    private void ProcessMenuAsked(object sender, ContextMenuEventArgs e)
    {
        if (e.CursorLeft >= 0 || sender is not ProcessLine { DataContext: ProcessRow row } line) return;
        e.Handled = true;
        var items = LineMenu(row);
        if (items.Count > 0) new ContextMenu { PlacementTarget = line, Placement = PlacementMode.Bottom, ItemsSource = items }.IsOpen = true;
    }

    // Gives the keyboard to a line of the process list, and scrolls there if needed. Only the lines in view exist.
    private void FocusLine(int index)
    {
        if (_processes.Count == 0) return;
        index = Math.Clamp(index, 0, _processes.Count - 1);
        (Inside<VirtualizingStackPanel>(ProcessList))?.BringIndexIntoViewPublic(index);
        ProcessList.UpdateLayout();
        if (ProcessList.ItemContainerGenerator.ContainerFromIndex(index) is { } place) Inside<ProcessLine>(place)?.Focus();

        // The first part of this kind within another.
        static T? Inside<T>(DependencyObject whole) where T : class
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(whole); i++)
            {
                var part = VisualTreeHelper.GetChild(whole, i);
                if (part as T is { } found || (found = Inside<T>(part)) != null) return found;
            }
            return null;
        }
    }

    // A click on a name brings that program's window to the front; with several windows, each click shows the next one.
    private void NameClicked(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ProcessRow { Gone: false, Use.Processes.Count: > 0 } row }) return;
        e.Handled = true;
        ShowWindowOf(row);
    }

    // Brings a window of a program to the front, or the terminal tab of a Claude session. Says so if there is no window.
    private async void ShowWindowOf(ProcessRow row)
    {
        if (row is not { Gone: false, Use: { Processes.Count: > 0 } use }) return;
        var ids = use.Processes.Select(p => p.Id).ToHashSet();
        var windows = AppWindows.List().Where(w => ids.Contains(w.ProcessId)).ToList();
        if (windows.Count == 0)
        {
            // A Claude session in a terminal has no window of its own, but the app knows which tab it is in.
            var sessions = _snapshot.Sessions.Where(s => ids.Contains(s.Pid)).ToList();
            if (sessions.Count == 1) App.GoTo(sessions[0]);
            else Say(use.Label != null ? $"This process has no window of its own. Click the name {Shown(use.Name)} above it to see the program's windows."
                : $"{Shown(use.Name)} has no window to show. It runs in the background or inside another program's window, such as a terminal.");
            return;
        }
        // The first click goes to the window used last. Further clicks go round all of them in a fixed order.
        var order = windows.Select(w => w.Handle).OrderBy(handle => handle).ToList();
        int last = order.IndexOf(_lastShown);
        _lastShown = last < 0 ? windows[0].Handle : order[(last + 1) % order.Count];
        IntPtr window = _lastShown;
        AppWindows.BringForward(window);
        // Restoring takes a moment.
        await Task.Delay(500);
        if (AppWindows.IsMinimized(window)) Say($"Windows did not allow restoring the {Shown(use.Name)} window, probably because it runs as administrator. Click it on the taskbar.");
    }

    // The wide right margin of the list includes the room for a scrollbar, so that the columns don't move when one appears.
    private void ProcessesScrolled(object sender, ScrollChangedEventArgs e)
    {
        bool bar = ((ScrollViewer)sender).ComputedVerticalScrollBarVisibility == Visibility.Visible;
        // As wide as the scrollbar in MainWindow.xaml.
        double width = bar ? 8 : 0;
        ProcessList.Padding = new(24, 0, 24 - width, 0);
    }

    // While the hourglass button is pressed, the app gives the list a new result only every 10 seconds.
    public bool Slow => Snail.IsChecked == true;

    // While the camera button is pressed, the list and the pies keep what they show.
    private bool Paused => Camera.IsChecked == true;

    // The camera button was pressed or released. Only one of camera and hourglass can be pressed, so the hourglass gives way and
    // comes back afterwards.
    private void CameraChanged(object sender, RoutedEventArgs e)
    {
        if (Paused)
        {
            _pressedAt = Moment.Now;
            _slowBeforePause = Slow;
            Snail.IsChecked = false;
        }
        else if (_slowBeforePause) Snail.IsChecked = true;
        ShowAge();
        ShowSummary();
    }

    // The hourglass button was pressed or released. Pressing it ends a pause.
    private void SlowChanged(object sender, RoutedEventArgs e)
    {
        if (Slow) Camera.IsChecked = false;
        ShowAge();
    }

    // Ends a pause: when the window is closed or collapsed, or the view changes.
    private void LetListRun()
    {
        Camera.IsChecked = false;
        ShowAge();
    }

    // Called about once a second: releases the camera after a minute, and counts the age of the values up.
    public void Tick()
    {
        if (Paused && Moment.Now - _pressedAt >= LongestPress) Resume();
        ShowAge();
    }

    // Writes how old the values in the list are. Without camera or hourglass they are new every second, so nothing is shown.
    private void ShowAge()
    {
        Age.Visibility = Paused || Slow ? Visibility.Visible : Visibility.Collapsed;
        if (Age.Visibility != Visibility.Visible) return;
        var now = Moment.Now;
        if (_refreshed == default)
        {
            Age.Text = "Measuring";
            return;
        }
        if (_quickValues && !Paused)
        {
            Age.Text = "First values; 10 s average follows";
            return;
        }
        Age.Text = $"Refreshed {(int)(now - _refreshed).TotalSeconds} s ago"
            + (Paused ? $" · ends in {Math.Max(0, (int)Math.Ceiling((LongestPress - (now - _pressedAt)).TotalSeconds))} s" : "");
    }

    // Lets the list move again. The newest values appear within a second (within five with the hourglass).
    private void Resume() => Camera.IsChecked = false;

    // A click anywhere ends the pause. A right click does not, so that a program can be stopped from the still list.
    // The buttons above the list and the search field are left out: the first two buttons switch by themselves, and the rest
    // only changes what is shown.
    private void WindowClicked(object sender, MouseButtonEventArgs e)
    {
        if (Paused && e.ChangedButton == MouseButton.Left && !(e.OriginalSource is Visual clicked && (Camera.IsAncestorOf(clicked) || Snail.IsAncestorOf(clicked) || Windowed.IsAncestorOf(clicked) || Mine.IsAncestorOf(clicked) || All.IsAncestorOf(clicked) || AllColumns.IsAncestorOf(clicked) || SearchField.IsAncestorOf(clicked) || IsRowAction(clicked)))) Resume();
    }

    // The arrow and the name of a line in the process list do something of their own, also in a paused list.
    private static bool IsRowAction(Visual clicked)
    {
        for (DependencyObject? part = clicked; part != null; part = VisualTreeHelper.GetParent(part))
            if (part is FrameworkElement { Tag: "RowAction" }) return true;
        return false;
    }

    // A right click on a line of the process list opens the menu that fits the line.
    private void ProcessRightClicked(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ProcessRow line } row) return;
        var items = LineMenu(line);
        if (items.Count == 0) return;
        OpenMenuAtMouse(row, items);
        e.Handled = true;
    }

    // What the menu of a line offers; nothing if there is nothing to do with it.
    private List<MenuItem> LineMenu(ProcessRow line)
    {
        List<MenuItem> items = [];
        if (line.Use is not { } use) return items;
        // "SMALL PROCESSES", for all programs together or within one: the same as clicking "click to see all".
        if (use.Combined || use.Name == ProcessMeter.Others)
            items.Add(MenuEntry("Show all processes", "", () => All.IsChecked = true));
        // The use that belongs to no process can't be stopped, only asked about.
        else if (use.Name == Unowned)
        {
            if (HasAssistant) items.Add(MenuEntry("What is this?", "", () => App.Ask(Questions.WhatIsRest(use.Cpu, use.Memory), "the use not tied to a process")));
        }
        // A closed program has nothing left to stop or to ask about.
        else if (!line.Gone && use.Processes.Count > 0)
            items = ProgramMenu(use);
        return items;
    }

    // The menu of one program, or of one process of an expanded program: ask about it, or stop it.
    private List<MenuItem> ProgramMenu(ProcessUse use)
    {
        List<MenuItem> items = [];
        if (HasAssistant) items.Add(MenuEntry("What is this?", "", () => AskAbout(use)));
        string shown = Shown(use.Name);
        // Some of the program's processes are frozen and others still work: offer to stop the frozen ones only.
        var frozen = use.Label == null ? FrozenOnes().Where(one => one.Program.Name == use.Name).ToList() : [];
        if (frozen.Count > 0 && frozen[0].Keys.Count < use.Count)
            items.Add(StopEntry($"Stop {frozen[0].Keys.Count} frozen {shown} {(frozen[0].Keys.Count == 1 ? "process" : "processes")}", () => ConfirmStopFrozen(frozen)));
        // One line of an expanded program is a single process, so its count is 1 and only that process is stopped.
        items.Add(StopEntry(use.Count > 1 ? $"Stop all {use.Count} {shown} processes" : $"Stop {shown}", () => ConfirmStop(use)));
        return items;
    }

    // A menu entry that stops something. It is red, because what is not saved is lost.
    private static MenuItem StopEntry(string text, Action chosen)
    {
        var item = MenuEntry(text, "", chosen);
        item.SetResourceReference(Control.ForegroundProperty, "Hung");
        return item;
    }

    // Whether the user chose an assistant in the settings; without one, the "What ...?" items are left out.
    private static bool HasAssistant => Settings.Current.Assistant != AssistantChoice.None;

    // Asks the assistant to explain the program, or one process of it. Only its names, kind and use are passed on.
    private void AskAbout(ProcessUse use)
    {
        string? kind = use.Label != null ? _details.Kind(use.Processes[0]) : null;
        App.Ask(Questions.WhatIs(use.Name, _icons.FullNameOf(use.Name), kind, use.Cpu, use.Memory), Shown(use.Name));
    }

    // Shows the chosen assistant in the settings. The pie charts only mention the right click while one is chosen.
    private void ShowAssistant()
    {
        AssistantList.Content = Questions.NameOf(Settings.Current.Assistant) + "  ▾";
        string hint = HasAssistant ? ". Right-click to ask what uses it." : "";
        CpuPie.ToolTip = "Processor use of the whole PC" + hint;
        MemoryPie.ToolTip = "Memory use of the whole PC" + hint;
        GpuPie.ToolTip = "Use of the graphics processor (GPU) by the whole PC: its busiest part" + hint;
        // Unknown until the first values are there; the tooltip then speaks of both kinds.
        GpuMemoryPie.ToolTip = (_totalGpu switch
        {
            { OwnMemory: true } => "Memory of the graphics card in use by the whole PC",
            { OwnMemory: false } => "Normal RAM in use by the graphics built into the processor, out of what they may borrow",
            _ => "Graphics memory in use by the whole PC",
        }) + hint;
        AddPieRingNotes();
    }

    // The drop-down list of assistants in the settings.
    private void AssistantClicked(object sender, RoutedEventArgs e)
    {
        var items = Enum.GetValues<AssistantChoice>().Select(choice =>
            MenuEntry(Questions.NameOf(choice), "", () => Settings.Current.Assistant = choice));
        OpenMenu(AssistantList, items, PlacementMode.Bottom);
    }

    // A right click on a pie chart offers to ask the assistant what fills it.
    private void PieRightClicked(object sender, MouseButtonEventArgs e)
    {
        if (!HasAssistant) return;
        var (what, name) = sender == MemoryPie ? (Resource.Memory, "RAM") : sender == GpuPie ? (Resource.Gpu, "GPU")
            : sender == GpuMemoryPie ? (Resource.GpuMemory, "GPU RAM") : (Resource.Cpu, "CPU");
        OpenMenuAtMouse((UIElement)sender, [MenuEntry($"What uses my {name}?", "", () => AskWhatUses(what))]);
        e.Handled = true;
    }

    // Passes on the eight programs that use most, with their names and use and nothing else.
    private void AskWhatUses(Resource what)
    {
        double? Use(ProcessUse p) => what switch { Resource.Memory => p.Memory, Resource.Gpu => p.Gpu, Resource.GpuMemory => p.GpuMemory, _ => p.Cpu };
        var top = _lastProcesses.Where(p => p.Processes.Count > 0).OrderByDescending(p => Use(p) ?? 0).Take(8)
            .Select(p => (p.Name, _icons.FullNameOf(p.Name), Use(p))).ToList();
        if (top.Count == 0)
        {
            Say("The list has no values yet. Try again in a few seconds.");
            return;
        }
        var (percent, topic) = what switch
        {
            Resource.Memory => (_totalMemory, "your memory use"),
            Resource.Gpu => (GpuPercent, "your graphics use"),
            Resource.GpuMemory => (_totalGpu?.MemoryPercent, "your graphics memory use"),
            _ => (_totalCpu, "your processor use"),
        };
        App.Ask(Questions.WhatUses(what, percent, top), topic);
    }

    // Asks before stopping, because unsaved work is lost. "use" holds the processes there were when the menu opened.
    private async void ConfirmStop(ProcessUse use)
    {
        if (ProcessStopper.IsVital(use.Name))
        {
            Say($"Windows needs {Shown(use.Name)} to run, so it can't be stopped from here.");
            return;
        }
        if (use.Name == System.Diagnostics.Process.GetCurrentProcess().ProcessName)
        {
            Say($"This is {Product.Name} itself. To stop it, right-click its icon next to the clock and choose Exit.");
            return;
        }
        // One process of a program is named with its number, so that it is clear that the others go on.
        string shown = Shown(use.Name);
        string what = use.Label != null ? $"the {shown} process {use.Processes[0].Id}"
            : use.Count > 1 ? $"all {use.Count} {shown} processes" : shown;
        string? claude = !use.Name.Equals("claude", StringComparison.OrdinalIgnoreCase) ? null
            : use.Label != null ? "This may end a Claude session or a part of the Claude desktop app."
            : "This ends your Claude sessions and the Claude desktop app.";
        if (new StopDialog($"Stop {what}?", claude) { Owner = this, Topmost = Topmost }.ShowDialog() != true) return;
        // Separately, so that the window keeps responding.
        int failed = await Task.Run(() => ProcessStopper.Stop(use.Processes));
        // A paused list would still show what was just stopped.
        Resume();
        Say(failed == 0 ? $"Stopped {(use.Label != null ? what : shown)}."
            : $"Windows did not allow stopping {(failed == use.Count ? shown : $"{failed} of the {shown} processes")}. It may belong to Windows or run as administrator.");
    }

    // Greys the programs that have closed. This also runs while the list itself is paused or waiting.
    public void MarkClosed(IReadOnlySet<ProcessKey> alive)
    {
        foreach (var row in _processes) row.Check(alive);
        _alive = alive;
        ShowFrozen();
    }

    // The processes that don't respond, by program, as far as they may be stopped from here and have not ended since.
    private List<(ProcessUse Program, List<ProcessKey> Keys)> FrozenOnes()
    {
        string own = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
        return _lastProcesses.Where(p => p.Hung > 0 && !ProcessStopper.IsVital(p.Name) && p.Name != own)
            .Select(p => (p, p.Parts.Where(part => part.Hung && (_alive == null || _alive.Contains(part.Key))).Select(part => part.Key).ToList()))
            .Where(one => one.Item2.Count > 0).ToList();
    }

    // What the button calls a program: with a number if several of its processes are frozen, and with the kind of the
    // process if it is one of several and Windows tells what it is.
    private string FrozenName((ProcessUse Program, List<ProcessKey> Keys) one)
    {
        if (one.Keys.Count > 1) return $"{Shown(one.Program.Name)} ({one.Keys.Count})";
        string? kind = one.Program.Count > 1 ? _details.Kind(one.Keys[0]) : null;
        string shown = Shown(one.Program.Name);
        return kind == null ? shown : $"{shown} ({kind.ToLowerInvariant()})";
    }

    // Shows or hides the button for the processes that don't respond.
    private void ShowFrozen()
    {
        var frozen = FrozenOnes();
        StopFrozen.Visibility = frozen.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (frozen.Count == 0) return;
        string text = $"Stop frozen {(frozen.Sum(one => one.Keys.Count) == 1 ? "process" : "processes")}: {string.Join(", ", frozen.Select(FrozenName))}";
        StopFrozen.Tag = text;
        System.Windows.Automation.AutomationProperties.SetName(StopFrozen, text);
    }

    // The red button stops the frozen processes of all programs.
    private void StopFrozenClicked(object sender, RoutedEventArgs e) => ConfirmStopFrozen(FrozenOnes());

    // WARNING: ends programs, and what they have not saved is lost. The user is asked first, with Cancel preselected, and
    // only the given processes, which did not respond at the click, are ended, not the others of the same program. Used by
    // the red button, and by the menu of a program of which only some processes are frozen.
    private async void ConfirmStopFrozen(List<(ProcessUse Program, List<ProcessKey> Keys)> frozen)
    {
        if (frozen.Count == 0) return;
        var keys = frozen.SelectMany(one => one.Keys).ToList();
        string names = string.Join(", ", frozen.Select(FrozenName));
        string? claude = frozen.Any(one => one.Program.Name.Equals("claude", StringComparison.OrdinalIgnoreCase))
            ? "This may end a Claude session or a part of the Claude desktop app." : null;
        if (new StopDialog($"Stop the frozen {(keys.Count == 1 ? "process" : "processes")}: {names}?", claude) { Owner = this, Topmost = Topmost }.ShowDialog() != true) return;
        // Separately, so that the window keeps responding.
        int failed = await Task.Run(() => ProcessStopper.Stop(keys));
        // The other processes of the same programs often end together with the stopped ones, so they get a moment for that
        // before the rest is counted. The user is told about the rest, because its line may move into "SMALL PROCESSES",
        // which looks as if everything had been stopped.
        await Task.Delay(500);
        var others = frozen.SelectMany(one => one.Program.Processes).Except(keys).ToList();
        int left = await Task.Run(() => ProcessStopper.CountRunning(others));
        string rest = left == 0 ? "" : left == 1 ? " 1 other process is still running." : $" {left} other processes are still running.";
        // A paused list would still show what was just stopped.
        Resume();
        Say(failed == 0 ? $"Stopped {names}.{rest}"
            : $"Windows did not allow stopping {(failed == keys.Count ? names : $"{failed} of them")}. It may belong to Windows or run as administrator.");
    }

    // Shows the folder of the user's own apps in the settings, and the button for them only while there is one.
    private void ShowMyApps()
    {
        string folder = Settings.Current.MyAppsFolder;
        bool set = folder.Length > 0;
        MyAppsFolderText.Text = set ? folder : "Not set";
        MyAppsFolderText.Opacity = set ? 1 : 0.5;
        ClearMyApps.Visibility = set ? Visibility.Visible : Visibility.Collapsed;
        Mine.Visibility = set ? Visibility.Visible : Visibility.Collapsed;
        Mine.ToolTip = $"Show only programs that run from {folder}";
        if (!set) Mine.IsChecked = false;
    }

    // Lets the user choose the folder with their own apps.
    private void MyAppsFolderClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose the folder with your own apps", InitialDirectory = Settings.Current.MyAppsFolder };
        if (dialog.ShowDialog(this) == true) Settings.Current.MyAppsFolder = dialog.FolderName;
    }

    // Takes that folder away again, and with it the button above the process list.
    private void ClearMyAppsClicked(object sender, RoutedEventArgs e) => Settings.Current.MyAppsFolder = "";

    // The choice between all programs and the busy ones has no effect while only those with a window, or only the user's
    // own apps, are listed.
    private void WindowedChanged(object sender, RoutedEventArgs e)
    {
        bool narrowed = Windowed.IsChecked == true || Mine.IsChecked == true;
        All.IsEnabled = !narrowed;
        All.Opacity = narrowed ? 0.4 : 1;
        // At once, also while the list is paused or waiting.
        Render();
        ShowSummary();
    }

    // The button that switches between all programs and the busy ones.
    private void AllChanged(object sender, RoutedEventArgs e)
    {
        ShowFilter();
        // At once, also while the list is paused or waiting: the values of all programs are already there.
        Render();
    }

    // Writes on that button what is listed now and what a click would do.
    private void ShowFilter()
    {
        bool all = All.IsChecked == true;
        string cpu = $"{Settings.Current.ListCpuPercent:0.#}%", memory = $"{Settings.Current.ListMemoryMb} MB";
        // The limit for the processor also counts for the graphics processor, if that is shown.
        string chip = Settings.Current.ShowGpu ? "CPU/GPU" : "CPU";
        LimitsRoom.Text = $">{cpu} {chip} or >{memory} RAM";
        AllText.Text = all ? "All processes" : LimitsRoom.Text;
        AllHint.Text = all ? "click to see the most demanding" : "click to see all";
        if (all) AllHint.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        else AllHint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        All.ToolTip = all ? $"Showing all processes. Click to show only those above {cpu} {chip} or {memory}."
            : $"Showing only processes above {cpu} {chip} or {memory}. Click to show all.";
    }

    // The four icons in the title bar, and the processor and memory use at the bottom.
    private void UsageClicked(object sender, RoutedEventArgs e) => App.ShowProcesses();
    private void ToStatisticsClicked(object sender, RoutedEventArgs e) => App.ShowStatistics();
    private void ToSessionsClicked(object sender, RoutedEventArgs e) => App.ShowWindow();
    private void ToSkillsClicked(object sender, RoutedEventArgs e) => App.ShowSkills();

    // With another width, other columns have room.
    private void ProcessesResized(object sender, SizeChangedEventArgs e) => FitColumns();

    // Whether the window is wide enough for the pie charts and bars of the process list.
    private bool _charts = true;
    // Whether it is also wide enough for the graphics processor, if the user wants that.
    private bool _gpuCharts;
    // The same for its memory, which comes next.
    private bool _gpuMemoryCharts;
    // Whether it is even wide enough for the column that tells what started a program.
    private bool _starters;
    // Whether it is wide enough for the column of file names.
    private bool _files;
    // Whether the list has processor values, so that the dashed 20% line has a meaning.
    private bool _marked;

    // The width at which the process list has room for its charts, more with large text: 16 for each step above the normal
    // size keeps the filter button beside the camera and the names readable.
    // The button for the user's own apps, if there is one, needs its room too.
    private static double ChartsWidth
    {
        get
        {
            double larger = Math.Max(0, Settings.Current.FontSize - Settings.NormalFont);
            return 800 + 16 * larger + (Settings.Current.MyAppsFolder.Length > 0 ? 48 + 2 * larger : 0);
        }
    }

    // What the further columns need at least, at this text size: the graphics processor and its memory (a number that ends 5.5 or
    // 7.5 times the text size from the left, so that its heading fits, then 10 of space and a bar of up to 90), the file names,
    // and what started a program, with the space before it.
    private static double GpuRoom => 5.5 * Settings.Current.FontSize + 100;
    private static double GpuMemoryRoom => 7.5 * Settings.Current.FontSize + 100;
    private static double FileRoom => 12.5 * Settings.Current.FontSize;
    private static double StarterRoom => 15 * Settings.Current.FontSize + 12;

    // The width at which the process list has room for all its columns.
    private static double FullWidth => ChartsWidth + (Settings.Current.ShowGpu ? GpuRoom + GpuMemoryRoom : 0) + FileRoom + StarterRoom;

    // Fits the columns of the process list to the width of the window. Narrow: only names and numbers, no charts. Normal:
    // with pie charts and bars, for processor and memory. Wide: also the graphics processor, if the user wants it. Wider still: the file
    // names, and then what started each program.
    // The lines and headings take the values set here by themselves.
    private void FitColumns()
    {
        double font = Settings.Current.FontSize;
        // Before it is first drawn, the list has no width yet; it is then set up as in a normal window.
        double width = Processes.ActualWidth > 0 ? Processes.ActualWidth : ChartsWidth;
        _charts = width >= ChartsWidth;
        Set("ChartVisibility", _charts ? Visibility.Visible : Visibility.Collapsed);

        // A line fills the list between its two edges of 24.
        Set("LineWidth", Math.Max(0, width - 48));

        // Without bars, each column is only as wide as its heading needs, and the numbers stand near its right edge.
        // Behind those of the last column, 10 more keep the plus of the button there apart from the heading.
        double cpu = _charts ? 160 : 5 * font, memory = _charts ? 251 : 6 * font + 10;
        Set("CpuWidth", new GridLength(cpu));
        Set("MemoryWidth", new GridLength(memory));
        Set("CpuMargin", new Thickness(_charts ? 0 : cpu - 76, 0, 0, 0));
        Set("MemoryMargin", new Thickness(_charts ? 71 : memory - 100, 0, 0, 0));
        Set("CpuHeadingMargin", new Thickness(0, 0, _charts ? 94 : 10, 0));
        Set("MemoryHeadingMargin", new Thickness(0, 0, _charts ? 94 : 14, 0));
        Set("AllColumnsWidth", _charts ? 28.0 : 24.0);
        // This one stands across the first two columns, right above the heading of the processor use.
        Set("CpuSpanMargin", new Thickness(0, 0, _charts ? 102 : 18, 3));

        // The graphics processor and its memory, if the user wants them, come first when the window gets wider, one after
        // the other and always with their charts.
        double room = width - ChartsWidth, gpuEnd = GpuRoom - 100, gpuMemoryEnd = GpuMemoryRoom - 100;
        bool gpu = Settings.Current.ShowGpu && room >= GpuRoom;
        if (Settings.Current.ShowGpu) room -= GpuRoom;
        bool gpuMemory = Settings.Current.ShowGpu && room >= GpuMemoryRoom;
        if (Settings.Current.ShowGpu) room -= GpuMemoryRoom;
        Set("GpuVisibility", gpu ? Visibility.Visible : Visibility.Collapsed);
        Set("GpuMemoryVisibility", gpuMemory ? Visibility.Visible : Visibility.Collapsed);
        Set("GpuWidth", new GridLength(gpu ? GpuRoom : 0));
        Set("GpuMemoryWidth", new GridLength(gpuMemory ? GpuMemoryRoom : 0));
        Set("GpuMargin", new Thickness(gpuEnd - 60, 0, 0, 0));
        Set("GpuMemoryMargin", new Thickness(gpuMemoryEnd - 80, 0, 0, 0));
        Set("GpuBarMargin", new Thickness(gpuEnd + 10, 0, 0, 0));
        Set("GpuMemoryBarMargin", new Thickness(gpuMemoryEnd + 10, 0, 0, 0));
        // The search field gets what the heading "Process" leaves of the first column (64 is the list's own edge).
        Set("SearchWidth", _charts ? 180.0 : Math.Clamp(width - 64 - cpu - memory - 50 - 6.5 * font, 60, 180));

        // First the file names appear, then the starters. A third of the room beyond that goes to the last column, up to a
        // limit; the rest goes to the names.
        double least = FileRoom, leastStarter = StarterRoom - 12;
        double beyond = room - FileRoom - StarterRoom;
        bool starters = beyond >= 0;
        Set("FileWidth", starters ? least : Math.Min(2 * least, least + Math.Max(0, room - least) / 3));
        Set("StarterWidth", Math.Min(2 * leastStarter, leastStarter + Math.Max(0, beyond) / 3));
        Set("StarterVisibility", starters ? Visibility.Visible : Visibility.Collapsed);
        bool files = room >= least;
        Set("FileVisibility", files ? Visibility.Visible : Visibility.Collapsed);

        // The tooltips of the names depend on which columns are there, and the order can depend on the graphics columns, so
        // the lines are drawn again when one of these comes or goes.
        bool other = (files, starters, gpu, gpuMemory) != (_files, _starters, _gpuCharts, _gpuMemoryCharts);
        (_files, _starters, _gpuCharts, _gpuMemoryCharts) = (files, starters, gpu, gpuMemory);
        ShowMark();
        ShowPieRingInfo();
        ShowAllColumns();
        ShowSummary();
        if (other && ShowsProcesses) Render();

        // Only real changes, because each one makes all lines look again.
        void Set(string name, object value)
        {
            if (!value.Equals(Processes.Resources[name])) Processes.Resources[name] = value;
        }
    }

    // Whether the window can't get any wider: it is maximized, or as wide as its monitor.
    private bool IsWidest
    {
        get
        {
            if (WindowState == WindowState.Maximized) return true;
            var (place, monitors) = (Desktop.PlaceOf(this), Desktop.Monitors());
            return monitors.Count > 0 && place.Width >= Placement.MonitorOf(place, monitors).Width;
        }
    }

    // Whether the button above the list is a minus: all columns are there, or as many as the monitor has room for.
    private bool _offersFewer;
    // Where the window was before the plus widened it, and where that put it.
    private (Area Before, Area After)? _widened;

    // Gives that button its sign: a plus while a wider window would show more columns, otherwise a minus.
    private void ShowAllColumns()
    {
        _offersFewer = _starters || IsWidest;
        // Symbols of Windows' icon font.
        AllColumns.Content = _offersFewer ? "\uE738" : "\uE710";
        string tip = _offersFewer ? "Show fewer columns: makes the window narrower" : "Show all columns: makes the window wider";
        AllColumns.ToolTip = tip;
        AutomationProperties.SetName(AllColumns, tip);
    }

    // The plus makes the window just wide enough for all columns, or as wide as its monitor. The minus makes it as wide as it
    // was before the plus. If that is not known, for example because the user widened the window by hand, or is no longer
    // narrow enough, only the charts for processor and memory stay.
    private void AllColumnsClicked(object sender, RoutedEventArgs e)
    {
        bool fewer = _offersFewer;
        if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
        // WPF counts in units of its own, and Windows in screen pixels. The window needs a little more than the list in it, and
        // one pixel more, so that no column is missing because of rounding.
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX, around = ActualWidth - Processes.ActualWidth;
        int Pixels(double units) => (int)Math.Ceiling((units + around) * scale) + 1;
        var now = Desktop.PlaceOf(this);
        int full = Pixels(FullWidth);
        if (!fewer)
        {
            Settings.Current.NarrowWidth = now.Width / scale;
            Desktop.Move(this, Placement.Widen(now, full, Desktop.Monitors()));
            _widened = (now, Desktop.PlaceOf(this));
        }
        // Not moved or resized since then: back to exactly the same place, because the plus may have moved it to the left.
        else if (_widened is { } step && step.After == now && step.Before.Width < full) Desktop.Move(this, step.Before);
        else
        {
            int narrow = Settings.Current.NarrowWidth is { } before && before * scale < full ? (int)Math.Round(before * scale) : Pixels(ChartsWidth);
            Desktop.Move(this, now with { Right = now.Left + Math.Min(now.Width, narrow) });
        }
        // The user wanted this place, so it is remembered like one the window was dragged to.
        (_putAt, _movedByWindows) = (null, false);
        RememberPlace();
    }

    // The dashed 20% line belongs to the bars, so it goes with them.
    private void ShowMark() => Mark.Visibility = MarkLabel.Visibility = _marked && _charts ? Visibility.Visible : Visibility.Collapsed;

    // A click on a heading of the process list sorts by that column.
    private void SortClicked(object sender, RoutedEventArgs e)
    {
        _order = sender == ByCpu ? Order.Cpu : sender == ByMemory ? Order.Memory
            : sender == ByGpu ? Order.Gpu : sender == ByGpuMemory ? Order.GpuMemory : Order.Name;
        ShowProcesses(_lastProcesses, sortOnly: true);
    }

    // Back from another view to the sessions.
    private void BackClicked(object sender, RoutedEventArgs e)
    {
        ShowsStatistics = ShowsSkills = false;
        ShowsProcesses = false;
        FocusList();
    }

    // Rebuilds the list from the newest look, for example after a setting changed.
    public void Refresh()
    {
        // Here too, because the text size can change while the window is open.
        FitMinimumWidth();
        var snapshot = _snapshot;

        // Work out which rows should be visible, in order, and how to fill each one.
        var wanted = new List<(string Key, Action<Row> Fill)>();
        // What is known about Chrome is only taken over here. Looking at Chrome happens elsewhere, at its own pace.
        var (browser, now) = (App.Browser, DateTime.UtcNow);
        int position = 0;
        foreach (var s in snapshot.Sessions)
        {
            // Sessions 1 to 9 get their own digit and the tenth gets 0, in the order of the keys on the keyboard.
            position++;
            string number = position < 10 ? position.ToString() : position == 10 ? "0" : "";
            var visible = s.Agents.Where(IsShown).ToList();
            wanted.Add((s.SessionId, r => r.Show(s, number, browser.SignOf(s, now), App.TabColourOf(s))));
            foreach (var a in visible) wanted.Add(($"{s.SessionId}/{a.Id}", r => r.Show(s, a, browser.SignOf(s, a, now))));
            // Agents that ended too long ago are only counted, in a line below the others. No agent has an empty name.
            if (visible.Count < s.Agents.Count)
            {
                var gone = s.Agents.Except(visible).ToList();
                wanted.Add(($"{s.SessionId}/", r => r.ShowEnded(s, gone, visible.Count > 0, Settings.Current.KeepEndedMinutes)));
            }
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

        Empty.Visibility = _rows.Count == 0 && !ShowsOther ? Visibility.Visible : Visibility.Collapsed;
        Empty.Text = snapshot.Problem ?? "No Claude sessions are running. They appear here as soon as you start one.";
        ShowSummary();
    }

    // The least width: more with large text, so that buttons and headings keep their room in every view and in the settings.
    // Never more than the screen offers. With 470, "Processes" just fits in the title bar beside the sound button.
    private void FitMinimumWidth()
    {
        MinWidth = Math.Min(SystemParameters.WorkArea.Width, 470 + 24 * Math.Max(0, Settings.Current.FontSize - Settings.NormalFont));
        // The columns depend on the text size, too.
        if (ShowsProcesses) FitColumns();
    }

    // Ended agents disappear after the time chosen in the settings, unless the user wants to see all of them.
    private bool IsShown(AgentInfo a) =>
        Settings.Current.ShowAllFinished || a.IsRecent(DateTime.UtcNow, TimeSpan.FromMinutes(Settings.Current.KeepEndedMinutes));

    // Marks the open view in the title bar, and shows at the bottom what belongs to it: the totals, the buttons and the processor
    // and memory use to the sessions, only a text to the others.
    private void ShowWays()
    {
        // While the settings are open, no view is.
        bool sessions = !ShowsOther && !ShowsSettings;
        ToSessions.IsChecked = sessions;
        ToSkills.IsChecked = ShowsSkills && !ShowsSettings;
        ToStatistics.IsChecked = ShowsStatistics && !ShowsSettings;
        ToProcesses.IsChecked = ShowsProcesses && !ShowsSettings;
        ShowHeading();
        Counts.Visibility = Usage.Visibility = SessionButtons.Visibility = sessions ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetRow(Summary, sessions ? 0 : 2);
        // Once the new texts have their sizes.
        Dispatcher.BeginInvoke(FitBottom, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    // The title says which view is open, followed by the app's name if there is room for both. If even the name of the view
    // doesn't fit, a shorter one stands there.
    private void ShowHeading()
    {
        var (name, shorter) = ShowsSettings ? ("Settings", "Settings")
            : ShowsProcesses ? ("Processes", "Processes")
            : ShowsStatistics ? ("Claude Usage", "Usage")
            : ShowsSkills ? ($"Extensions: {Skills.KindName}", Skills.KindName)
            : ("Claude Code sessions", "Sessions");
        AppName.Text = $"·  {Product.Name}";
        // What the room holds besides the text of the title: its margins, and the sound button if there is one.
        double room = HeadingRoom.ActualWidth - Heading.Margin.Left - Heading.Margin.Right - (Sound.Visibility == Visibility.Visible ? Sound.Width : 0);
        // Before the window has a width, the name of the view is assumed to fit. This runs again as soon as it has one.
        bool unknown = HeadingRoom.ActualWidth <= 0;
        double width = WidthOf(Heading, name);
        Heading.Text = unknown || width <= room ? name : shorter;
        AppName.Visibility = !unknown && width + WidthOf(AppName, AppName.Text) + AppName.Margin.Right <= room ? Visibility.Visible : Visibility.Collapsed;

        // How wide a text would be in the font of one of the two, rounded up. It is measured with a text that is not in the
        // window, so that nothing in the window has to be arranged again.
        static double WidthOf(TextBlock like, string text)
        {
            var sample = new TextBlock { Text = text, FontFamily = like.FontFamily, FontSize = like.FontSize, FontWeight = like.FontWeight };
            sample.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            return Math.Ceiling(sample.DesiredSize.Width) + 1;
        }
    }

    // With another width, the bottom may have to be arranged differently.
    private void BottomSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) FitBottom();
    }

    // Puts the buttons for closed and new sessions beside the totals, or on a line of their own above them if the window is
    // too narrow for that.
    private void FitBottom()
    {
        // The widths are those of the last layout; when one changes, this runs again. The margins set below are left out and
        // counted as they are side by side, or the two arrangements could keep swapping at a width between them.
        static double Width(FrameworkElement part) =>
            part.Visibility == Visibility.Visible ? part.DesiredSize.Width - part.Margin.Left - part.Margin.Right : 0;
        double needed = Width(Counts) + Width(SessionButtons) + 4 + Usage.DesiredSize.Width;
        // The room comes from what the bottom stands in: its own width would grow with what doesn't fit. Before the window has a
        // width, there is assumed to be room.
        double room = ((FrameworkElement)Bottom.Parent).ActualWidth - Bottom.Margin.Left - Bottom.Margin.Right;
        bool wide = room <= 0 || needed <= room;
        Grid.SetColumn(SessionButtons, wide ? 1 : 0);
        Grid.SetColumnSpan(SessionButtons, wide ? 1 : 4);
        Grid.SetRow(SessionButtons, wide ? 2 : 1);
        // The buttons have some empty room around their text, which is taken back at the left and bottom to line up with the rest.
        SessionButtons.Margin = wide ? new(4, 0, 0, -4) : new(-6, 0, 0, 4);
    }

    // Fills the bottom: the totals in two lines, and a recent message or problem, or what the other views have to say.
    private void ShowSummary()
    {
        var t = _snapshot.Totals;
        int all = _snapshot.Sessions.Count;
        // Said whenever the process list is filtered, because the pies are not.
        string pies = _charts ? "The pies show the whole PC." : WholePc;
        SessionCount.Text = Count(all, "session");
        AgentCount.Text = $"{Count(t.Agents, "agent")} running";
        WorkingCount.Text = $"{t.Working} working";
        NeedsYouCount.Text = $"{t.NeedsYou} {(t.NeedsYou == 1 ? "needs" : "need")} you";
        StoppedCount.Text = $"{t.Stopped} stopped";
        StoppedCount.Visibility = t.Stopped > 0 ? Visibility.Visible : Visibility.Collapsed;
        Summary.Text = Moment.Now < _messageUntil ? _message
            : ShowsSettings ? "Every change is applied and saved at once."
            : ShowsStatistics ? "From Claude Code's logs on this PC. The numbers are kept, also after it deletes its logs."
            : ShowsSkills ? Skills.Summary
            : ShowsProcesses && Paused ? "Paused. Press Esc or click to continue."
            : ShowsProcesses && Sought.Length > 0 ? (_processes.Count > 0 ? $"Press Esc to show the whole list again. Only {Narrowed()}. " : $"No program's name contains \"{Sought}\". ") + pies
            : ShowsProcesses && Mine.IsChecked == true ? (_processes.Count == 0 ? "None of your apps is running. " : $"Only {Narrowed()}. ") + pies
            : ShowsProcesses && Windowed.IsChecked == true ? "Only programs with a window. " + pies
            : ShowsProcesses && !_charts ? WholePc
            // Programs share graphics memory, and the GPU has parts that work side by side, so those lines have no fixed sum.
            : ShowsProcesses && _gpuMemoryCharts ? "CPU and RAM rows add up to the used part of the pies (+/- rounding). GPU rows don't. Programs share GPU RAM, so its total can be higher than the pie."
            : ShowsProcesses && _gpuCharts ? "CPU and RAM rows add up to the used part of the pies (+/- rounding). GPU rows don't, because programs share it."
            : ShowsProcesses ? "Rows add up to the used part of the pies (+/- rounding)."
            : _snapshot.Problem != null && all > 0 ? _snapshot.Problem : "";
        // Below what the process list says about its numbers: which columns a wider window would add. Not under a message, while
        // the list is paused or during a search, when the line tells something more urgent.
        if (ShowsProcesses && !ShowsSettings && !Paused && Sought.Length == 0 && !(Moment.Now < _messageUntil) && MoreColumns is { Length: > 0 } more)
            Summary.Text += "\n" + more;
        // Without a text, no empty line stays above the totals.
        Summary.Visibility = Summary.Text == "" ? Visibility.Collapsed : Visibility.Visible;
    }

    // Tells that a wider window shows more, and what, in the order in which it appears (see FitColumns). Empty once everything
    // is there, and in a window that can't get wider.
    private string MoreColumns
    {
        get
        {
            if (_offersFewer) return "";
            var missing = new List<string>();
            if (!_charts) missing.Add("charts");
            if (Settings.Current.ShowGpu && !_gpuCharts) missing.Add("GPU");
            if (Settings.Current.ShowGpu && !_gpuMemoryCharts) missing.Add("GPU RAM");
            if (!_files) missing.Add("File");
            if (!_starters) missing.Add("Started by");
            return missing.Count == 0 ? "" : "Click + or make the window wider to see more: " + string.Join(", ", missing) + ".";
        }
    }

    // The use of the whole PC in words, for a window too narrow for the pies.
    private string WholePc => $"Whole PC: CPU {(_totalCpu is { } cpu ? $"{cpu}%" : "–")}{(_speed is { Speed: not null } speed ? $" ({speed.Short})" : "")}, RAM {(_totalMemory is { } memory ? $"{memory}%" : "–")}";

    // The use of the graphics processor in whole percent.
    private int? GpuPercent => _totalGpu is { } gpu ? (int)Math.Round(gpu.Percent) : null;

    // Writes a number with its word in the singular or plural.
    private static string Count(int n, string word) => n == 1 ? $"1 {word}" : $"{n} {word}s";

    // Shows the processor and memory use. A number without a text is hidden.
    public void ShowUsage((string? Text, Brush? Colour) cpu, (string? Text, Brush? Colour) memory)
    {
        Theme.ShowNumber(Cpu, CpuValue, cpu);
        Theme.ShowNumber(Memory, MemoryValue, memory);
    }

    // Draws the pies above the process list. No value means "not known yet", or for the graphics processor also "not wanted".
    public void ShowPies(int? cpu, int? memory, GpuTotals? gpu = null, CpuSpeed? speed = null)
    {
        if (Paused) return;
        ShowPie(CpuPie, CpuSlice, CpuPieValue, cpu);
        ShowPie(MemoryPie, MemorySlice, MemoryPieValue, memory);

        // The same share in gigabytes: used of all there is. Worked out from the whole percent, so it matches the pie.
        double gigabytes = PcMemory / (1024.0 * 1024 * 1024);
        MemoryGigabytes.Text = memory is { } share ? $"{share / 100.0 * gigabytes:0}/{gigabytes:0} GB" : "";
        (_totalCpu, _totalMemory) = (cpu, memory);
        ShowSpeed(speed);
        ShowGpuPies(gpu);
        Render();
    }

    // The line below the pies: how fast the processor runs, the power mode and the power source. It is quiet grey, and orange
    // only while the processor is held back, which it then also says in words.
    private void ShowSpeed(CpuSpeed? speed)
    {
        _speed = speed;
        SpeedLine.Visibility = speed == null ? Visibility.Collapsed : Visibility.Visible;
        if (speed == null) return;
        SpeedText.Text = speed.Line + (speed.Source != null ? "  ·  " : "");
        Plug.Visibility = speed.Source is { PluggedIn: true } ? Visibility.Visible : Visibility.Collapsed;
        Battery.Visibility = speed.Source is { PluggedIn: false } ? Visibility.Visible : Visibility.Collapsed;
        Battery.Text = CpuSpeed.BatterySign(speed.Source?.Percent);
        // Screen readers get words instead of the sign.
        AutomationProperties.SetName(SpeedLine, speed.Spoken);
        if (speed.HeldBack) SpeedLine.Foreground = Theme.Ink(Tone.NeedsYou);
        else SpeedLine.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        (SpeedMeaning.Text, SpeedAbout.Text, SpeedFacts.Text) = (speed.Meaning, speed.About, speed.Facts);
        // A part without a text takes no room.
        foreach (var part in new[] { SpeedAbout, SpeedFacts }) part.Visibility = part.Text == "" ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetHelpText(SpeedLine, speed.Explanation);
    }

    // The two pies of the graphics processor. They have no grey part, because the lines of the list don't add up to them.
    private void ShowGpuPies(GpuTotals? gpu)
    {
        bool other = gpu?.OwnMemory != _totalGpu?.OwnMemory;
        _totalGpu = gpu;
        ShowPie(GpuPie, GpuSlice, GpuPieValue, GpuPercent);
        ShowPie(GpuMemoryPie, GpuMemorySlice, GpuMemoryPieValue, gpu?.MemoryPercent);
        const double gigabyte = 1024.0 * 1024 * 1024;
        GpuGigabytes.Text = gpu is { MemoryTotal: > 0 } ? $"{gpu.Memory / gigabyte:0.0}/{gpu.MemoryTotal / gigabyte:0} GB" : "";
        // The tooltip says which kind of memory it is.
        if (other) ShowAssistant();
    }

    // Fills one pie clockwise from the top. The slice is orange or red when the use is high, like the number.
    private static void ShowPie(UIElement whole, System.Windows.Shapes.Path slice, TextBlock number, int? percent)
    {
        // The number is coloured by the same rule as those in the strip and at the bottom of the window.
        Theme.ShowNumber(whole, number, (percent == null ? "–" : $"{percent}%", Theme.UsageInk(percent)));
        if (Theme.UsageInk(percent) is { } warning) slice.Fill = warning;
        else slice.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Accent");

        slice.Data = Wedge(0, percent ?? 0);
    }

    // The piece of a pie between two percentages, clockwise from the top. Nothing if there is nothing between them.
    private static Geometry? Wedge(double from, double to)
    {
        // Half the width of the pie, as in MainWindow.xaml.
        const double radius = 36;
        var centre = new System.Windows.Point(radius, radius);
        if (to - from <= 0) return null;
        // A full circle can't be drawn as a slice, because it would start and end at the same point.
        if (to - from >= 100) return new EllipseGeometry(centre, radius, radius);
        System.Windows.Point Edge(double percent) =>
            new(radius + radius * Math.Sin(percent / 50 * Math.PI), radius - radius * Math.Cos(percent / 50 * Math.PI));
        var arc = new ArcSegment(Edge(to), new(radius, radius), 0, to - from > 50, SweepDirection.Clockwise, true);
        return new PathGeometry([new PathFigure(centre, [new LineSegment(Edge(from), true), arc], true)]);
    }

    // Shows which sounds are on, or hides the button if there is no plugin that makes sounds.
    public void ShowSound(SoundMode? mode) => Theme.ShowSound(Sound, mode);

    // Shows a message in the bottom line for a few seconds. An empty one takes away the one that is there.
    public void Say(string message)
    {
        _message = message;
        _messageUntil = Moment.Now + TimeSpan.FromSeconds(message == "" ? 0 : 8);
        ShowSummary();
    }

    // A click on a row goes to its session; for an agent, that is the session it belongs to.
    private void RowClicked(object sender, MouseButtonEventArgs e)
    {
        // The globe in the row has its own meaning; see below.
        for (var at = e.OriginalSource as DependencyObject; at is Visual && at != sender; at = VisualTreeHelper.GetParent(at))
            if (at is Button) return;
        if (sender is ListBoxItem { DataContext: Row row }) App.GoTo(row.Session);
    }

    // The globe in a row goes to Claude's tab in Chrome.
    private void BrowserClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Row row } globe) GoToBrowser(row, globe);
    }

    // Goes to the tab. If it is not certain which group of tabs belongs to the session, the user chooses from a menu.
    private void GoToBrowser(Row row, UIElement place) => App.GoToBrowser(row.Session, row.BrowserUse, groups =>
        new ContextMenu
        {
            PlacementTarget = place, Placement = PlacementMode.Bottom,
            ItemsSource = groups.Select(g => MenuEntry(g.Tabs.Count > 0 ? g.Tabs[0] : "Empty group", g.Tabs.Count > 1 ? $"and {g.Tabs.Count - 1} more" : "", () => App.ShowInBrowser(g, ""))).ToList(),
        }.IsOpen = true);

    // The orange or red button above the list.
    private void AlertClicked(object sender, RoutedEventArgs e) => App.GoToWaiting();

    // The button "+ New session".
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

    // The button "Reopen session".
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

    // Shows a menu next to a button: above it for those in the bottom line, below it in the settings.
    private static void OpenMenu(Button button, IEnumerable<MenuItem> entries, PlacementMode side = PlacementMode.Top)
    {
        var menu = new ContextMenu { PlacementTarget = button, Placement = side, ItemsSource = entries.ToList() };
        // Above a button, both start at the left. On many PCs Windows would line up their right ends instead, and as these
        // buttons stand at the left of the window, a wide menu would then reach far out of it.
        if (side == PlacementMode.Top)
        {
            menu.Placement = PlacementMode.Custom;
            menu.CustomPopupPlacementCallback = (size, _, _) => [new(new(0, -size.Height), PopupPrimaryAxis.Horizontal)];
        }
        menu.IsOpen = true;
    }

    // Opens a menu where the mouse is, for a right click.
    private static void OpenMenuAtMouse(UIElement target, List<MenuItem> entries) =>
        new ContextMenu { PlacementTarget = target, Placement = PlacementMode.MousePoint, ItemsSource = entries }.IsOpen = true;

    // Makes a menu entry of a main text and a greyer detail; either can be empty.
    // The text goes into its own element, because a menu would swallow the first "_" of a folder name.
    internal static MenuItem MenuEntry(string text, string detail, Action chosen)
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
    private const string ProjectPage = "https://github.com/avatorl/VitalSignsStrip";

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
        // While typing in a text field, the keys belong to the text. Esc is the exception; see below.
        else if (Keyboard.FocusedElement is System.Windows.Controls.TextBox && e.Key != Key.Escape) return;
        // The settings hide everything else, so Esc and Backspace first close them. The other keys do nothing there.
        else if (ShowsSettings && e.Key is (Key.Escape or Key.Back)) ToggleSettings();
        else if (ShowsSettings && e.Key != Key.A) return;
        // Keys that act on the session list do nothing while the processes are shown.
        else if (ShowsOther && e.Key == Key.Back) BackClicked(sender, e);
        else if (ShowsOther && e.Key is not (Key.Escape or Key.A)) return;
        // A digit alone: go to that session; 0 means the tenth.
        else if (number >= 0 && Keyboard.Modifiers == ModifierKeys.None)
        {
            int index = number == 0 ? 9 : number - 1;
            if (index < _snapshot.Sessions.Count) App.GoTo(_snapshot.Sessions[index]);
            else Say($"There is no session number {index + 1}.");
        }
        // Esc first ends a pause of the process list.
        else if (e.Key == Key.Escape && Paused) Resume();
        // Then it empties the search field.
        else if (e.Key == Key.Escape && ShowsProcesses && Search.Text.Length > 0) Search.Text = "";
        else if (e.Key == Key.Escape && ShowsSkills && Skills.ClearSearch()) { }
        // Otherwise it collapses the window.
        else if (e.Key == Key.Escape) App.Collapse();
        else if (e.Key == Key.Enter && List.IsKeyboardFocusWithin && List.SelectedItem is Row row) App.GoTo(row.Session);
        // B: go to Claude's tab in Chrome, for the chosen row.
        else if (e.Key == Key.B && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (List.SelectedItem is Row { Browser: not BrowserSign.None } chosen) GoToBrowser(chosen, List.ItemContainerGenerator.ContainerFromItem(chosen) as UIElement ?? List);
            else Say("Choose a line with a globe first, using the arrow keys. B then goes to its tab in Chrome.");
        }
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
    public void FocusList()
    {
        // While another view is shown, the window itself takes the keyboard, so that Esc works.
        if (ShowsOther) { Focusable = true; Focus(); }
        else List.Focus();
    }

    // Opens or closes the settings, and gives the keyboard to what is shown then.
    private void ToggleSettings()
    {
        ShowsSettings = !ShowsSettings;
        if (ShowsSettings) SettingsPanel.Focus();
        else FocusList();
    }

    // The buttons in the title bar.
    private void SoundClicked(object sender, RoutedEventArgs e) => App.SwitchSound();
    private void SettingsClicked(object sender, RoutedEventArgs e) => ToggleSettings();
    private void CollapseClicked(object sender, RoutedEventArgs e) => App.Collapse();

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
