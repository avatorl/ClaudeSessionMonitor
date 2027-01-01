// Starts the app, switches between the full window and the strip, keeps the tray icon next to the clock,
// and looks for changes once a second.
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using VitalSignsStrip.Core;
using Microsoft.Win32;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

// Load the Windows libraries that this app calls only from Windows' own folder. Otherwise Windows would look in the app's
// folder first, where a harmful file with the same name could be waiting, for example among downloads.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace VitalSignsStrip;

// The app itself. It owns both views and the tray icon, and runs the loop that looks for changes.
public partial class App : Application
{
    // Numbers by which Windows reports which of the two shortcuts was pressed.
    private const int ToggleKey = 1, WaitingKey = 2;
    private readonly CancellationTokenSource _stop = new();
    // Errors the user has already been shown; the alert button leaves them out.
    private readonly HashSet<string> _seenErrors = [];
    private readonly CpuMeter _cpu = new();
    private readonly TerminalLocator _terminals = new();
    // The colours of the terminal tabs, for the list of sessions.
    private readonly TabColours _tabColours;
    private readonly ProcessMeter _processes = new();
    // Watches Claude's tabs in Chrome by itself, at its own pace.
    private BrowserWatch? _browser;
    private string _browserError = "";
    // Whether the plugin that makes the sounds is there. Without it, the sound buttons are hidden.
    private bool _hasSounds;
    private bool _readingProcesses;
    // For the pies above the process list: their own processor meter, because it averages over the list's interval,
    // and the memory readings to average.
    private readonly CpuMeter _pieCpu = new();
    private long _pieMemory;
    private int _pieSamples;
    private bool _pieStarted;
    // How fast the processor runs, in which power mode and on which power source. Measured together with the pies.
    private readonly CpuSpeedMeter _speed = new();
    // Until the first 10-second average is there, the list shows the values of one second. These measure them once;
    // _quickAt is when they began, _quickShown says that they are in the list, and _averaged that an average was there.
    private Moment _quickAt;
    private bool _quickShown;
    private readonly ProcessMeter _quick = new();
    private readonly CpuMeter _quickCpu = new();
    private bool _averaged;
    // While the strip or the sessions are shown, the processes are looked at every 10 seconds, so that their list can
    // open with an average straight away. This is the latest result and when the last look was.
    private (List<ProcessUse> Processes, int? Cpu, int? Memory, GpuTotals? Gpu, CpuSpeed Speed, Moment At, int Seconds)? _latest;
    private Moment _measuredAt;
    private static readonly TimeSpan BackgroundPace = TimeSpan.FromSeconds(10);
    private EventWaitHandle? _showSignal;
    private RegisteredWaitHandle? _showWait;
    // Unexpected errors: where they are noted, when the latest ones were, and whether the app is ending because of them.
    private static readonly ErrorLog Errors = new(Path.Combine(Product.Folder, "errors.log"));
    private const int MostErrors = 10;
    private readonly Queue<Moment> _errors = [];
    private bool _ending;
    // What the user was told about each part of the watching, and when, so that nothing is repeated every second.
    private readonly Dictionary<string, (string Message, Moment At)> _told = [];
    private static readonly TimeSpan TellAgain = TimeSpan.FromMinutes(10);
    // A message from while neither view was open, shown when one opens soon after.
    private (string Text, Moment At)? _unread;
    // While the PC is locked nobody sees the app, so it looks only once a minute. The signal ends such a wait at once.
    private bool _locked;
    private readonly SemaphoreSlim _unlocked = new(0, 1);
    private Forms.NotifyIcon? _tray;
    private MainWindow? _window;
    private StripWindow? _strip;
    private StripBand? _band;
    private DispatcherTimer? _save;
    private Snapshot _snapshot = Snapshot.Empty;
    // The session that the alert button led to last, so that the next click goes to the next one.
    private string? _lastWaitingShown;
    // The colour and number in the tray icon now. It is only drawn again when they change.
    private (Drawing.Color, int)? _iconShown;

    // The colours are read from the tabs that the other part finds.
    public App() => _tabColours = new TabColours(_terminals);

    // Prepares everything when the app starts: settings, both views, shortcuts and the tray icon. Then the watching begins.
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        WatchForErrors();
        try { Start(e.Args); }
        catch (Exception problem) { EndAfterFailedStart(problem); }
    }

    // Everything the start consists of.
    private void Start(string[] arguments)
    {
        // The app had another name before. If that version is still running, there would be two strips, so it has to go first.
        if (Product.EarlierIsRunning())
        {
            MessageBox.Show($"The earlier version of this app, {Product.EarlierName}, is still running. Right-click its round icon next to the clock and choose Exit, then start {Product.Name} again. Your settings and usage numbers are kept.", Product.Name);
            Shutdown();
            return;
        }
        // Only one copy runs at a time. A second start just asks the first one to show its window.
        bool first;
        try { _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, Product.SignalOf(Product.Id), out first); }
        // Windows doesn't let a normal program signal one that runs as administrator.
        catch (UnauthorizedAccessException)
        {
            MessageBox.Show($"{Product.Name} is already running as administrator. Use its round icon next to the clock, or exit it there and start it again normally.", Product.Name);
            Shutdown();
            return;
        }
        if (!first)
        {
            // Windows only lets the program the user just started come to the front; pass that right on.
            AllowSetForegroundWindow(-1 /* any program */);
            _showSignal.Set();
            Shutdown();
            return;
        }
        // Show the window whenever a second start gives the signal (see above). -1 means: wait without a time limit.
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showSignal, (_, _) => Dispatcher.BeginInvoke(ShowWindow), null, -1, false);

        Autostart.TakeOverEarlier();
        Settings.Load();
        Theme.Apply();
        _window = new MainWindow();
        _strip = new StripWindow();
        _window.Topmost = Settings.Current.AlwaysOnTop;
        Settings.Current.PropertyChanged += SettingChanged;
        // The band follows the strip's place and height. It is there while either view is open, not only the strip:
        // otherwise all maximized windows would change size each time the strip is expanded or collapsed.
        _strip.Band = _band = new StripBand(_strip.StayInPlace);
        Settings.Current.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName is nameof(Settings.KeepSpace) or nameof(Settings.FontSize) or nameof(Settings.StripLeft) or nameof(Settings.StripTop)) UpdateBand();
        };
        _window.IsVisibleChanged += (_, _) => UpdateBand();
        _strip.IsVisibleChanged += (_, _) => UpdateBand();
        // Save shortly after the last change, so dragging a slider does not write the file dozens of times.
        _save = new DispatcherTimer { Interval = TimeSpan.FromSeconds(0.7) };
        _save.Tick += (_, _) => SaveSettings();
        // Follow Windows when the user switches it between dark and light mode.
        SystemEvents.UserPreferenceChanged += WindowsLookChanged;
        SystemEvents.DisplaySettingsChanged += MonitorsChanged;
        SystemEvents.TimeChanged += ClockChanged;
        SystemEvents.SessionSwitch += LockChanged;
        // Windows reports the shortcuts to a window, so the full window must exist and pass them on, even while it is hidden.
        HwndSource.FromHwnd(new WindowInteropHelper(_window).EnsureHandle())!.AddHook(OnWindowMessage);
        RegisterShortcut();
        CreateTray();
        _window.ShowCollapseTip();
        UpdateIcon(Snapshot.Empty);
        // At sign-in a full window would be in the way, so then the app opens as the strip.
        if (arguments.Contains(Autostart.Argument))
        {
            Collapse();
            // Once everything else is done, get the full window ready, so that it opens at once when clicked.
            Dispatcher.BeginInvoke(_window.Prepare, DispatcherPriority.ApplicationIdle);
        }
        else ShowWindow();
        if (Settings.Current.Problem is { } problem) Say(problem);
        // Both of these are called on the thread that watches Chrome. The window is only told that there is something new.
        _browser = new BrowserWatch(
            changed: () => Dispatcher.BeginInvoke(() => { if (_window.IsVisible) _window.Refresh(); }),
            failed: error =>
            {
                // The same error can come at every look; it is noted once.
                if (_browserError == error.Message) return;
                _browserError = error.Message;
                Errors.Note("Looking at Claude's tabs in Chrome", error);
            });
        _ = WatchAsync();
    }

    // The latest that is known about Claude's tabs in Chrome.
    public BrowserLook Browser => _browser?.Latest ?? BrowserLook.Empty;

    // The latest that is known about the colour of a session's terminal tab.
    public TabColour? TabColourOf(SessionInfo session) => _tabColours.Of(session);

    // Decides what happens after an unexpected error, wherever in the app it occurs. Each one is noted in the error log.
    private void WatchForErrors()
    {
        // In a click, a key press or the drawing. That must not end the app: explain it and carry on, unless errors keep coming.
        DispatcherUnhandledException += (_, problem) =>
        {
            problem.Handled = true;
            Errors.Note("Working in the window", problem.Exception);
            if (_ending) return;
            var now = Moment.Now;
            _errors.Enqueue(now);
            while (now - _errors.Peek() > TimeSpan.FromMinutes(1)) _errors.Dequeue();
            if (_errors.Count > MostErrors)
                End($"{Product.Name} keeps running into errors, so it closes now. Please start it again. Your Claude sessions are not affected.\n\nDetails: {problem.Exception.Message}\nMore is in {LogPlace}");
            else Say($"Something went wrong, but the app keeps running. If it happens again, exit and restart it. (Details: {problem.Exception.Message})");
        };
        // In work beside the window whose result nobody waited for. It has no consequences, but should not go unnoticed.
        TaskScheduler.UnobservedTaskException += (_, problem) =>
        {
            Errors.Note("Working in the background", problem.Exception);
            problem.SetObserved();
        };
        // Anywhere else. .NET ends the app right after this, so the user is told why it disappears.
        AppDomain.CurrentDomain.UnhandledException += (_, problem) =>
        {
            var error = problem.ExceptionObject as Exception ?? new InvalidOperationException("Unknown error");
            Errors.Note("Ending because of an error", error);
            if (!_ending) MessageBox.Show($"{Product.Name} has to close because of an error. Please start it again. Your Claude sessions are not affected.\n\nDetails: {error.Message}\nMore is in {LogPlace}", Product.Name);
        };
    }

    // The error log as the user can type it in Explorer.
    private static string LogPlace => $@"%APPDATA%\{Path.GetFileName(Product.Folder)}\errors.log";

    // The app could not start completely. Half an app would be worse than none: without a window or icon it could not even
    // be closed, and it would keep every later start from working.
    private void EndAfterFailedStart(Exception problem)
    {
        Errors.Note("Starting", problem);
        End($"{Product.Name} could not start. Please try again. If that doesn't help, restart Windows or install the app again.\n\nDetails: {problem.Message}\nMore is in {LogPlace}");
    }

    // Tells the user why and ends the app.
    private void End(string message)
    {
        _ending = true;
        _stop.Cancel();
        // From now on another copy may start, also while the message is still open. Both have to go for that.
        _showWait?.Unregister(null);
        _showSignal?.Dispose();
        MessageBox.Show(message, Product.Name);
        Shutdown(1);
    }

    // Looks at the PC every second, away from the window's own thread so the window never freezes.
    // While neither view is open only the tray icon needs the information, so every third second is enough.
    private async Task WatchAsync()
    {
        var reader = new ClaudeReader(ClaudeReader.DefaultFolder, _terminals.Find);
        var sounds = new SoundSwitch(ClaudeReader.DefaultFolder);
        var learning = Task.CompletedTask;
        while (!_stop.IsCancellationRequested)
        {
            // The sessions come first, because they are what the app is for. Whatever goes wrong in one part must neither end
            // the watching nor stop the other parts; the next round starts afresh.
            await Try("The sessions could not be updated just now.", async () =>
            {
                var snapshot = await Task.Run(reader.Read, _stop.Token);
                if (_stop.IsCancellationRequested) return;
                _snapshot = snapshot;
                // Only hands the sessions over. Chrome is looked at on a thread of its own, however long that takes.
                _browser!.Update(snapshot.Sessions, listIsOpen: !_locked && _window!.IsVisible, stripIsOpen: !_locked && _strip!.IsVisible);
                // Forget seen errors that are over, so that the same trouble tomorrow is pointed out again.
                _seenErrors.IntersectWith(snapshot.Sessions.Where(s => s.State == SessionState.Stopped).Select(ErrorKey));
                _window!.Tick();
                _window.Show(snapshot);
                _strip!.Show(snapshot);
                UpdateIcon(snapshot);
                // Separate from the rest, so that a terminal that does not answer cannot delay the list.
                // The colours of the tabs are only looked at while the list that shows them is open.
                bool needsColours = !_locked && _window.ShowsSessions;
                if (learning.IsCompleted) learning = Task.Run(() =>
                {
                    _terminals.LearnTabs(snapshot.Sessions);
                    if (needsColours) _tabColours.Look(snapshot.Sessions);
                });
            });
            // Every second while the process list is open, every 10 seconds behind the strip or the sessions, and not at all
            // while the app is only next to the clock or the PC is locked.
            await Try("The processes could not be updated just now.", async () =>
            {
                if (_locked) ForgetProcesses();
                else if (_window!.IsVisible && _window.ShowsProcesses) await ReadProcessesAsync();
                else if (_window.IsVisible || _strip!.IsVisible) await MeasureInBackgroundAsync();
                else ForgetProcesses();
            });
            await Try("The processor and memory use could not be updated just now.", () => { UpdateUsage(); return Task.CompletedTask; });
            await Try("The sound setting could not be read just now.", async () =>
            {
                _hasSounds = await Task.Run(sounds.PluginIsOn, _stop.Token);
                ShowSound();
            });
            await Try("Your token use or settings could not be saved just now.", () =>
            {
                // The settings file was in use by another program before; perhaps it is free now.
                if (Settings.Current.FileIsBusy && Settings.Current.Read())
                {
                    _save!.Start();
                    if (_strip!.IsVisible) _strip.StayInPlace();
                }
                _window!.Statistics.CollectDaily();
                return Task.CompletedTask;
            });
            bool visible = _window!.IsVisible || _strip!.IsVisible;
            // The locked PC is still looked at now and then, in case Windows does not report the unlocking.
            try { await _unlocked.WaitAsync(_locked ? 60_000 : visible ? 1000 : 3000, _stop.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    // Does one part of a round. An error is noted, and the user is told, but only if it is new or has gone on for long.
    private async Task Try(string failed, Func<Task> part)
    {
        if (_stop.IsCancellationRequested) return;
        try { await part(); }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception e)
        {
            Errors.Note(failed, e);
            string message = $"{failed} Trying again. (Details: {e.Message})";
            if (_told.TryGetValue(failed, out var last) && last.Message == message && Moment.Now - last.At < TellAgain) return;
            _told[failed] = (message, Moment.Now);
            Say(message);
        }
    }

    // Windows reports that the PC was locked or unlocked.
    private void LockChanged(object sender, SessionSwitchEventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        if (e.Reason == SessionSwitchReason.SessionLock) _locked = true;
        else if (e.Reason is SessionSwitchReason.SessionUnlock)
        {
            _locked = false;
            // Look at once.
            if (_unlocked.CurrentCount == 0) _unlocked.Release();
        }
    });

    // Looks at the processes away from the window's thread and hands them to the list. Only one look runs at a time, because the meter compares with its previous one.
    private async Task ReadProcessesAsync()
    {
        if (_readingProcesses) return;
        _readingProcesses = true;
        try
        {
            // With the hourglass button pressed, a result comes only every 10 seconds.
            var every = TimeSpan.FromSeconds(_window!.Slow ? 10 : 0);
            var found = await Task.Run(() => _processes.Read(every));
            if (MemoryMeter.Measure() is { } used) (_pieMemory, _pieSamples) = (_pieMemory + used, _pieSamples + 1);
            _window.MarkClosed(_processes.Alive);
            if (found != null) CountFrozen(found);
            if (found == null)
            {
                // The processor pie starts measuring together with the list, so both cover the same seconds.
                if (!_pieStarted) _pieCpu.Measure();
                _pieStarted = true;
                // With the hourglass pressed the list must not keep changing, so these values are taken only once. The second
                // look comes about a second after the first: over a shorter time the processor use would be a poor guess.
                if (_averaged || _quickShown || Moment.Now - _quickAt < TimeSpan.FromSeconds(0.9)) return;
                var now = await Task.Run(() => _quick.Read(TimeSpan.Zero));
                CountFrozen(now!);
                int? quickCpu = _quickCpu.Measure();
                var quickSpeed = await Task.Run(() => _speed.Read(quickCpu));
                _window.MarkClosed(_processes.Alive);
                _window.ShowProcesses(now!, quick: true);
                _window.ShowPies(quickCpu, MemoryMeter.Measure(), _quick.Gpu, quickSpeed);
                // The very first look has no processor use yet.
                _quickShown = now!.Any(p => p.Cpu != null);
                if (!_quickShown) _quickAt = Moment.Now;
                return;
            }
            _pieStarted = true;
            _averaged = true;
            _quick.Reset();
            _quickCpu.Reset();
            (_quickAt, _quickShown) = (default, false);
            int? pieCpu = _pieCpu.Measure();
            var speed = await Task.Run(() => _speed.Read(pieCpu));
            int? pieMemory = _pieSamples > 0 ? (int)Math.Round((double)_pieMemory / _pieSamples) : null;
            (_pieMemory, _pieSamples) = (0, 0);
            // With the hourglass pressed a result covers 10 seconds, otherwise the one second since the last look.
            int seconds = every > TimeSpan.Zero ? (int)every.TotalSeconds : 1;
            _window.ShowProcesses(found, seconds: seconds);
            _window.ShowPies(pieCpu, pieMemory, _processes.Gpu, speed);
            _measuredAt = Moment.Now;
            _latest = (found, pieCpu, pieMemory, _processes.Gpu, speed, _measuredAt, seconds);
        }
        finally { _readingProcesses = false; }
    }

    // One look at the processes without showing it.
    private async Task MeasureInBackgroundAsync()
    {
        // A little early is fine: the loop doesn't come round at exact seconds.
        if (_readingProcesses || Moment.Now - _measuredAt < BackgroundPace - TimeSpan.FromSeconds(0.5)) return;
        _readingProcesses = true;
        try
        {
            var found = (await Task.Run(() => _processes.Read(TimeSpan.Zero)))!;
            CountFrozen(found);
            _measuredAt = Moment.Now;
            int? pieCpu = _pieCpu.Measure();
            var speed = await Task.Run(() => _speed.Read(pieCpu));
            (_pieMemory, _pieSamples, _pieStarted) = (0, 0, true);
            // The very first look only starts the measuring: it has no processor use yet.
            if (!found.Any(p => p.Cpu != null)) return;
            _latest = (found, pieCpu, MemoryMeter.Measure(), _processes.Gpu, speed, _measuredAt, (int)BackgroundPace.TotalSeconds);
            _averaged = true;
        }
        finally { _readingProcesses = false; }
    }

    // Notes for the strip how many processes don't respond, leaving out those that can't be stopped from the list, so
    // that the number fits its button.
    private void CountFrozen(List<ProcessUse> found)
    {
        string own = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
        _strip!.ShowFrozen(found.Where(p => !ProcessStopper.IsVital(p.Name) && p.Name != own).Sum(p => p.Hung));
    }

    // Forgets earlier looks at the processes, so that the next one does not average over the time in between.
    private void ForgetProcesses()
    {
        _processes.Reset();
        _pieCpu.Reset();
        (_pieMemory, _pieSamples) = (0, 0);
        _pieStarted = false;
        _quick.Reset();
        _quickCpu.Reset();
        _speed.Reset();
        (_quickAt, _quickShown) = (default, false);
        _averaged = false;
        _latest = null;
        _measuredAt = default;
        _strip!.ShowFrozen(0);
    }

    // Measures and shows the PC's processor and memory use in the full window and the strip.
    // Nothing is asked for while no view is open to show it in.
    private void UpdateUsage()
    {
        bool visible = !_locked && (_window!.IsVisible || _strip!.IsVisible);
        if (!visible) _cpu.Reset();
        int? cpu = visible ? _cpu.Measure() : null;
        int? memory = visible ? MemoryMeter.Measure() : null;

        var shownCpu = Describe(cpu);
        var shownMemory = Describe(memory);
        _window!.ShowUsage(shownCpu, shownMemory);
        _strip!.ShowUsage(shownCpu, shownMemory);

        // A dash means that there is no value yet.
        static (string?, System.Windows.Media.Brush?) Describe(int? percent) =>
            (percent == null ? "–" : $"{percent}%", Theme.UsageInk(percent));
    }

    // Shows in both views which sounds are on. The user can also change that with the plugin's /sound command.
    private void ShowSound()
    {
        SoundMode? mode = _hasSounds ? SoundSwitch.Current : null;
        _window!.ShowSound(mode);
        _strip!.ShowSound(mode);
    }

    // Switches the sounds of all Claude sessions to the next setting: on, only alerts, off.
    public void SwitchSound()
    {
        try { SoundSwitch.Set(SoundSwitch.After(SoundSwitch.Current)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Say($"Windows did not allow changing the sound setting. Type /sound in a Claude session instead. (Details: {e.Message})");
        }
        ShowSound();
    }

    // Builds the tray icon and its right-click menu.
    private void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Show window", null, (_, _) => ShowWindow());
        menu.Items.Add("Go to the session that needs me", null, (_, _) => GoToWaiting());
        var collapse = menu.Items.Add("Collapse to strip", null, (_, _) => Collapse());
        // A tick stands before this one while the strip is hidden. There is nothing to collapse to then.
        var hideStrip = new Forms.ToolStripMenuItem("Hide strip", null, (_, _) => Settings.Current.HideStrip = !Settings.Current.HideStrip);
        menu.Items.Add(hideStrip);
        menu.Opening += (_, _) => (hideStrip.Checked, collapse.Enabled) = (Settings.Current.HideStrip, !Settings.Current.HideStrip);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Shutdown());
        _tray = new Forms.NotifyIcon { ContextMenuStrip = menu, Visible = true };
        _tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) ShowWindow(); };
    }

    // Shows the full window with the sessions, the processes, the statistics or the skills.
    public void ShowWindow() => Open(processes: false);
    public void ShowProcesses() => Open(processes: true);
    public void ShowStatistics() => Open(processes: false, statistics: true);
    public void ShowSkills() => Open(processes: false, skills: true);

    // Shows the full window instead of the strip and gives it the keyboard.
    private async void Open(bool processes, bool statistics = false, bool skills = false)
    {
        _window!.ShowsSettings = false;
        _window.ShowsStatistics = _window.ShowsSkills = false;
        _window.ShowsProcesses = processes;
        _window.ShowsStatistics = statistics;
        _window.ShowsSkills = skills;
        _strip!.Hide();
        _window!.ShowInPlace();
        // The list is not kept up to date while hidden.
        _window.Refresh();
        _window.Activate();
        _window.FocusList();
        TellUnread();
        // A first look right away, so that the list isn't empty for a second.
        if (!processes) return;
        // The latest result from behind the strip is shown at once, if it is still fresh.
        if (_latest is { } latest && Moment.Now - latest.At < BackgroundPace + TimeSpan.FromSeconds(2))
        {
            _window.ShowProcesses(latest.Processes, taken: latest.At, seconds: latest.Seconds);
            _window.ShowPies(latest.Cpu, latest.Memory, latest.Gpu, latest.Speed);
        }
        else ForgetProcesses();
        await ReadProcessesAsync();
    }

    // The user switched "Hide strip" next to the clock: the strip and its band go at once, or come back. While the full window
    // is open, the strip waits until that is collapsed, as always.
    private void HideOrShowStrip()
    {
        _window!.ShowCollapseTip();
        if (Settings.Current.HideStrip) _strip!.Hide();
        else if (!_window.IsVisible) Collapse();
        UpdateBand();
    }

    // Shows the strip instead of the full window. Each returns to its own last place.
    public void Collapse()
    {
        if (_strip!.IsVisible) return;
        // While the user has the strip hidden, only the icon next to the clock stays.
        if (!Settings.Current.HideStrip) _strip.ShowOnMonitorOf(_window!);
        _window!.Conceal();
        if (_strip.IsVisible) TellUnread();
    }

    // The shortcut: collapse if the window is in use, otherwise bring it up from the strip, tray or background.
    private void Toggle()
    {
        if (_window!.IsVisible && _window.IsActive) Collapse();
        else ShowWindow();
    }

    // The sessions to point out to the user: first those waiting for approval or an answer (longest wait first), then
    // those stopped by an error that the user has not looked at yet.
    public List<SessionInfo> Attention() =>
        _snapshot.Sessions.Where(s => s.State == SessionState.NeedsYou).OrderBy(s => s.StatusSinceUtc)
            .Concat(_snapshot.Sessions.Where(s => s.State == SessionState.Stopped && !_seenErrors.Contains(ErrorKey(s))).OrderByDescending(s => s.Error!.AtUtc))
            .ToList();

    // Identifies one error. The end of a usage limit counts as news, so it is pointed out once more.
    private static string ErrorKey(SessionInfo s) => $"{s.SessionId} {s.Error?.AtUtc:O} {s.Error?.LimitIsOver}";

    // The text of the alert button. A limit affects the whole account, so its time matters more than the session's name.
    public static string AlertText(SessionInfo s) =>
        s.Error is { ResetsUtc: not null, LimitIsOver: false } ? $"{s.StatusText}  ·  {s.Activity}" : $"{s.StatusText}: {s.Name}";

    // Goes to the session that needs attention. If there are several, each call goes to the next one.
    public void GoToWaiting()
    {
        var waiting = Attention();
        if (waiting.Count == 0)
        {
            Say("No session needs you right now.");
            return;
        }
        int last = waiting.FindIndex(s => s.SessionId == _lastWaitingShown);
        var next = waiting[(last + 1) % waiting.Count];
        _lastWaitingShown = next.SessionId;
        GoTo(next);
    }

    // Brings a session to the front: its terminal tab, or the desktop app. A slow program must not freeze this app, so it runs
    // separately.
    public async void GoTo(SessionInfo s)
    {
        // The user has now been shown this error, so stop pointing it out. The red dot stays until work goes on.
        // One limit usually stops several sessions; seeing it once is enough.
        if (s.State == SessionState.Stopped)
            foreach (var other in _snapshot.Sessions.Where(o => o.State == SessionState.Stopped
                         && (o.SessionId == s.SessionId || (o.Error!.ResetsUtc != null && o.Error.ResetsUtc == s.Error!.ResetsUtc && !o.Error.LimitIsOver))))
                _seenErrors.Add(ErrorKey(other));
        if (s.Host == SessionHost.Desktop)
        {
            await GoToDesktop(s);
            return;
        }
        if (s.TerminalWindow == IntPtr.Zero && s.JobId != "")
        {
            await GoToBackground(s);
            return;
        }
        if (s.TerminalWindow == IntPtr.Zero)
        {
            Say("This session runs neither in a Windows Terminal window nor in the Claude desktop app, so it can't be shown from here. Please open the program it runs in.");
            return;
        }
        var sessions = _snapshot.Sessions;
        bool found = await Task.Run(() => _terminals.Show(s, sessions));
        if (!found) Say("The terminal window is in front, but the right tab could not be identified. Please pick the tab yourself this time.");
        else if (Settings.Current.CollapseAfterSwitch && _window!.IsVisible) Collapse();
    }

    // Goes to the tab in Chrome that a session or agent uses. If it is not certain which group of tabs is the session's, "choose"
    // gets those it may be.
    public void GoToBrowser(SessionInfo s, BrowserUse? use, Action<IReadOnlyList<ChromeGroup>> choose)
    {
        var groups = Browser.CandidatesFor(s.SessionId);
        if (groups.Count > 1) choose(groups);
        else ShowInBrowser(groups.Count == 1 ? groups[0] : null, use?.Title ?? "");
    }

    // Brings a group of tabs to the front, and in it the tab with this title. Without a group, Chrome itself. Chrome can take
    // a moment to answer, so this runs separately.
    public async void ShowInBrowser(ChromeGroup? group, string title)
    {
        var names = _snapshot.Sessions.Select(s => s.Name).ToHashSet();
        if (group != null && await Task.Run(() => ChromeTabs.Show(group, title, names)))
        {
            if (Settings.Current.CollapseAfterSwitch && _window!.IsVisible) Collapse();
        }
        else if (group != null || await Task.Run(ChromeTabs.ShowAny)) Say("Chrome is in front, but Claude's tab could not be found. It may be closed already. If not, look for the group of tabs called Claude.");
        else Say("No window of Chrome was found. Claude's tab may be closed already, or it is in another browser.");
    }

    // Shows a background session: the tab that already displays it, or otherwise a new terminal window that does.
    private async Task GoToBackground(SessionInfo s)
    {
        if (await Task.Run(() => TerminalLocator.ShowByTitle(s.Name)))
        {
            if (Settings.Current.CollapseAfterSwitch && _window!.IsVisible) Collapse();
            return;
        }
        // A folder that was removed meanwhile must not prevent opening the session.
        OpenTerminal(Directory.Exists(s.Folder) ? s.Folder : Settings.Current.DefaultFolder,
            folder => SessionStarter.Attach(folder, s.JobId), $"Opening {s.Name}");
    }

    // Opens a session in the Claude desktop app.
    private async Task GoToDesktop(SessionInfo s)
    {
        // Windows only lets the program the user just clicked come to the front; pass that right on to the desktop app.
        AllowSetForegroundWindow(-1 /* any program */);
        try { await Task.Run(() => DesktopApp.Show(s.DesktopId)); }
        // Windows knows no program for the desktop app's links, or could not start it.
        catch (Exception e) when (e is Win32Exception or FileNotFoundException)
        {
            Say($"The Claude desktop app could not be opened. Please open it yourself, or update or reinstall it. (Details: {e.Message})");
            return;
        }
        if (!DesktopApp.CanFind(s.DesktopId)) Say("The Claude desktop app is open, but the right session could not be identified. Please pick it yourself this time.");
        else if (Settings.Current.CollapseAfterSwitch && _window!.IsVisible) Collapse();
    }

    // The identification numbers of all sessions that are running now.
    public HashSet<string> RunningSessions() => _snapshot.Sessions.Select(s => s.SessionId).ToHashSet();

    // Starts Claude in a new terminal window, with a closed session if one is given. The session appears in the list by
    // itself a few seconds later.
    public void StartSession(string folder, ClosedSession? reopen = null)
    {
        // It may have been reopened elsewhere while the menu was open. Two copies of one session would get mixed up.
        if (reopen != null && _snapshot.Sessions.FirstOrDefault(s => s.SessionId == reopen.Id) is { } running)
        {
            GoTo(running);
            return;
        }
        OpenTerminal(folder, f => SessionStarter.Start(f, reopen?.Id), reopen != null ? $"Reopening {reopen.Name}" : $"Starting Claude in {folder}");
    }

    // Asks the chosen assistant about processes: opens its page in the default web browser.
    // WARNING: the question leaves the PC. It only holds what "Questions" puts in it, and only a click on a
    // "What ...?" item gets here.
    public void Ask(string question, string about)
    {
        var assistant = Settings.Current.Assistant;
        string name = Questions.NameOf(assistant);
        try
        {
            // Windows hands a web address to the default browser. Nothing comes back.
            using var browser = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Questions.Link(assistant, question)) { UseShellExecute = true });
            _window!.Say($"Opening {name} to ask about {about}");
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            _window!.Say($"The web browser could not be opened. Check that Windows has a default browser. Details: {e.Message}");
        }
    }

    // Opens a new terminal window with "start" and shows "message", or tells the user what stands in the way.
    private void OpenTerminal(string folder, Action<string> start, string message)
    {
        if (!Directory.Exists(folder))
        {
            Say($"The folder {folder} does not exist any more. Choose another one, or change the default folder in the settings.");
            return;
        }
        if (!SessionStarter.HasPowerShell7())
        {
            Say("PowerShell 7 was not found. Install it from the Microsoft Store, then restart this app and try again.");
            return;
        }
        try
        {
            start(folder);
            Say(message);
            if (Settings.Current.CollapseAfterSwitch && _window!.IsVisible) Collapse();
        }
        // Windows Terminal was not found or could not be started.
        catch (Exception e) when (e is Win32Exception or FileNotFoundException)
        {
            Say($"Windows Terminal could not be started. Install or repair it from the Microsoft Store and try again. (Details: {e.Message})");
        }
    }

    // Shows a message for a few seconds in whichever view is open. If none is, it waits for one.
    public void Say(string message)
    {
        // An error can come before the views exist.
        _unread = _window?.IsVisible == true || _strip?.IsVisible == true ? null : (message, Moment.Now);
        _window?.Say(message);
        _strip?.Say(message);
    }

    // Shows a message that came while no view was open. After some minutes it would only confuse.
    private void TellUnread()
    {
        if (_unread is { } message && Moment.Now - message.At < TimeSpan.FromMinutes(5)) Say(message.Text);
        _unread = null;
    }

    // Writes the settings file, and tells the user if that fails.
    private void SaveSettings()
    {
        _save!.Stop();
        Settings.Current.Save();
        if (Settings.Current.Problem is { } problem) Say(problem);
    }

    // Applies a changed setting right away. Settings not listed here are looked up when they are needed.
    private void SettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        // This one is not kept in the settings file, so there is nothing to save.
        if (e.PropertyName == nameof(Settings.StartWithWindows))
        {
            if (Autostart.Problem is { } problem) Say(problem);
            return;
        }
        // If the settings file could not be read, the user's own choices may still be in it. The app noting where its windows
        // are is no reason to replace it then; only a choice the user makes now is.
        if (Settings.Current.FileIsUnread && Settings.IsPlace(e.PropertyName)) return;
        _save!.Stop();
        _save.Start();
        switch (e.PropertyName)
        {
            case nameof(Settings.Theme) or nameof(Settings.FontSize) or nameof(Settings.Transparency):
                RefreshLook();
                break;
            case nameof(Settings.Shortcut):
                RegisterShortcut();
                break;
            case nameof(Settings.HideStrip):
                HideOrShowStrip();
                break;
            case nameof(Settings.AlwaysOnTop):
                _window!.Topmost = Settings.Current.AlwaysOnTop;
                break;
            // Said right when the user allows the categories, not only at the first try.
            case nameof(Settings.AiAssistance):
                if (Settings.Current.AiAssistance && !Categorizer.IsAvailable()) Say(Categorizer.NotFound);
                break;
            case nameof(Settings.ShowAllFinished) or nameof(Settings.KeepEndedMinutes):
                _window!.Refresh();
                break;
        }
    }

    // Gives both views the current colours, text size and glass.
    private void RefreshLook()
    {
        Theme.Apply();
        Theme.ApplyGlass(_window!);
        Theme.ApplyGlass(_strip!);
        _window!.Refresh();
        _strip!.Refresh();
    }

    // A monitor was connected, removed or resized, so the strip and its band may have to move.
    private void MonitorsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(_strip!.StayInPlace);
        UpdateBand();
    }

    // Reserves the band for the strip, or gives it back. It waits until the app has finished what it is doing, because one
    // view closes just before the other opens, and the band should not disappear in between.
    private void UpdateBand() => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
    {
        bool wanted = Settings.Current is { KeepSpace: true, HideStrip: false } && (_window!.IsVisible || _strip!.IsVisible);
        _band!.Want(wanted && Settings.Current is { StripLeft: { } left, StripTop: { } top } ? (left, top) : null, Settings.Current.FontSize * 2);
    });

    // The clock or time zone was changed. .NET remembers the time zone, so it must be told to look it up again.
    private void ClockChanged(object? sender, EventArgs e) => TimeZoneInfo.ClearCachedData();

    // The user changed something about how Windows looks. It only matters here if the app follows Windows' dark or light mode.
    private void WindowsLookChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General && Settings.Current.Theme == ThemeChoice.Automatic)
            Dispatcher.BeginInvoke(RefreshLook);
    }

    // Asks Windows to report the chosen key combinations even while another program is in use.
    // This lasts only while the app runs. Windows refuses if another program already uses the combination.
    private void RegisterShortcut()
    {
        IntPtr handle = new WindowInteropHelper(_window!).Handle;
        UnregisterHotKey(handle, ToggleKey);
        UnregisterHotKey(handle, WaitingKey);
        const uint alt = 1, ctrl = 2, shift = 4, noRepeat = 0x4000, end = 0x23, home = 0x24, f11 = 0x7A, f12 = 0x7B;
        // The single "&" is on purpose: unlike "&&", it asks for the second shortcut even if the first one was refused.
        bool accepted = Settings.Current.Shortcut switch
        {
            ShortcutChoice.CtrlAltHome => RegisterHotKey(handle, ToggleKey, ctrl | alt | noRepeat, home)
                & RegisterHotKey(handle, WaitingKey, ctrl | alt | noRepeat, end),
            ShortcutChoice.CtrlShiftF12 => RegisterHotKey(handle, ToggleKey, ctrl | shift | noRepeat, f12)
                & RegisterHotKey(handle, WaitingKey, ctrl | shift | noRepeat, f11),
            _ => true,
        };
        if (!accepted) Say("Another program already uses one of these keyboard shortcuts. Please choose the other pair in the settings.");
    }

    // Receives the messages Windows sends to the full window, and reacts when one says that a shortcut was pressed.
    private IntPtr OnWindowMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int shortcutPressed = 0x0312;
        if (message == shortcutPressed)
        {
            handled = true;
            if (wParam == WaitingKey) GoToWaiting();
            else Toggle();
        }
        return IntPtr.Zero;
    }

    // Colours the icon by what matters most, and shows the number of working sessions in it (none if it is 0).
    private void UpdateIcon(Snapshot snapshot)
    {
        var t = snapshot.Totals;
        int working = t.Working, agents = t.Agents;
        // The line break (\n) gives two rows of about the same length. Without it, Windows makes a wide first row and a very short second one.
        string tip = $"Claude: {snapshot.Sessions.Count} sessions, {working} working\n{t.NeedsYou} need you, {t.Stopped} stopped, {agents} agents";
        if (_tray!.Text != tip) _tray.Text = tip;

        // These are the dark-mode colours of Theme.Apply. Change them in both places.
        var color = t.NeedsYou > 0 ? Drawing.Color.FromArgb(255, 123, 84)     // orange: a session needs the user
            : Attention().Count > 0 ? Drawing.Color.FromArgb(255, 79, 109)    // red: stopped by an error, not looked at yet
            : working > 0 ? Drawing.Color.FromArgb(61, 220, 132)              // green: working
            : agents > 0 ? Drawing.Color.FromArgb(255, 216, 74)               // yellow: only subagents are running
            : Drawing.Color.FromArgb(163, 170, 181);                          // grey: idle
        if (_iconShown == (color, working)) return;
        _iconShown = (color, working);

        // Draw the icon in memory; no image file is involved.
        using var bitmap = new Drawing.Bitmap(32, 32);
        using (var g = Drawing.Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = Drawing.Text.TextRenderingHint.AntiAlias;
            using var fill = new Drawing.SolidBrush(color);
            g.FillEllipse(fill, 1, 1, 30, 30);
            if (working > 0)
            {
                using var font = new Drawing.Font("Segoe UI", working > 9 ? 15 : 20, Drawing.FontStyle.Bold, Drawing.GraphicsUnit.Pixel);
                using var center = new Drawing.StringFormat { Alignment = Drawing.StringAlignment.Center, LineAlignment = Drawing.StringAlignment.Center };
                g.DrawString(working > 99 ? "99" : working.ToString(), font, Drawing.Brushes.Black, new Drawing.RectangleF(0, 0, 32, 33), center);
            }
        }
        // Copy the icon, then release the original: Windows does not free it by itself.
        IntPtr handle = bitmap.GetHicon();
        var old = _tray.Icon;
        using (var temporary = Drawing.Icon.FromHandle(handle)) _tray.Icon = (Drawing.Icon)temporary.Clone();
        DestroyIcon(handle);
        // The old icon may only go once neither the tray nor the window uses it any more.
        _window!.SetIcon(_tray.Icon.Handle);
        old?.Dispose();
    }

    // Cleans up however the app ends: through "Exit" or because Windows shuts down.
    protected override void OnExit(ExitEventArgs e)
    {
        _stop.Cancel();
        if (_save?.IsEnabled == true || Settings.Current.IsUnsaved) Settings.Current.Save();
        SystemEvents.UserPreferenceChanged -= WindowsLookChanged;
        SystemEvents.DisplaySettingsChanged -= MonitorsChanged;
        SystemEvents.TimeChanged -= ClockChanged;
        SystemEvents.SessionSwitch -= LockChanged;
        // Without this the icon would stay next to the clock until the mouse passes over it.
        _tray?.Dispose();
        // Windows must not report a new power mode to an app that is gone.
        _speed.Dispose();
        // Give the space at the top of the screen back.
        _band?.Dispose();
        base.OnExit(e);
    }

    // Declarations of the Windows functions used above.
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
}
