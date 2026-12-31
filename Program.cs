// The strip: an always-on-top window over the readers in Core/, which come from the Windows original.
using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using VitalSignsStrip.Core;

if (args.Contains("--selftest")) return SelfTest.Run();
if (args.Contains("--print"))
{
    var look = new ClaudeReader(ClaudeReader.DefaultFolder, _ => new Dictionary<int, IntPtr>()).Read();
    Console.WriteLine(look.Problem ?? look.Totals.ToString());
    foreach (var s in look.Sessions) Console.WriteLine($"{s.StatusText,-16} {s.Name} ({s.Agents.Count} agents) {s.Activity}");
    return 0;
}
return AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);

class App : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.MainWindow = new Strip();
    }
}

class Strip : Window
{
    static readonly TimeSpan KeepEnded = TimeSpan.FromMinutes(10);
    readonly ClaudeReader _reader = new(ClaudeReader.DefaultFolder, _ => new Dictionary<int, IntPtr>());
    readonly TextBlock _summary = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly StackPanel _list = new() { Spacing = 2, Margin = new(8, 0, 8, 8) };
    readonly ScrollViewer _scroll;
    readonly Border _bar;
    readonly Dictionary<int, TimeSpan> _cpuTimes = [];
    long _cpuAt;
    bool _blink, _reading;

    static readonly string AppFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), "VitalSignsStrip");
    static readonly string PositionFile = Path.Combine(AppFolder, "window.txt");
    readonly UsageStats _usage = new(ClaudeReader.DefaultFolder, Path.Combine(AppFolder, "usage"));
    readonly StackPanel _stats = new() { Spacing = 2, Margin = new(8, 0, 8, 8) };
    readonly TrayIcon _tray = new() { ToolTipText = "Vital Signs Strip" };
    readonly Dictionary<IBrush, WindowIcon> _icons = [];
    PixelPoint? _savedPosition;
    bool _collecting;

    public Strip()
    {
        Title = "Vital Signs Strip";
        Width = 780;
        SizeToContent = SizeToContent.Height;
        Topmost = true;
        CanResize = false;
        WindowDecorations = WindowDecorations.BorderOnly;

        var toggle = new Button { Content = "▾" };
        var sum = new Button { Content = "Σ" };
        var close = new Button { Content = "✕" };
        ToolTip.SetTip(toggle, "Sessions");
        ToolTip.SetTip(sum, "Token statistics");
        ToolTip.SetTip(close, "Quit");
        var row = new DockPanel { Margin = new(8, 4) };
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(toggle, Dock.Right);
        DockPanel.SetDock(sum, Dock.Right);
        row.Children.Add(close);
        row.Children.Add(toggle);
        row.Children.Add(sum);
        row.Children.Add(_summary);
        _bar = new Border { Child = row, Background = Brushes.Transparent };
        _scroll = new ScrollViewer { MaxHeight = 500, IsVisible = false };

        close.Click += (_, _) => Close();
        // One panel below the strip: the button of the open one closes it.
        void Open(Control view)
        {
            _scroll.IsVisible = !_scroll.IsVisible || _scroll.Content != view;
            _scroll.Content = view;
            toggle.Content = _scroll.IsVisible && view == _list ? "▴" : "▾";
        }
        toggle.Click += (_, _) => Open(_list);
        sum.Click += (_, _) => Open(_stats);
        _bar.PointerPressed += (_, e) => BeginMoveDrag(e);
        Content = new StackPanel { Children = { _bar, _scroll } };

        var show = new NativeMenuItem("Show or hide");
        show.Click += (_, _) => { if (IsVisible) Hide(); else { Show(); Activate(); } };
        var quit = new NativeMenuItem("Quit");
        quit.Click += (_, _) => Close();
        var login = new NativeMenuItem("Start at login") { ToggleType = MenuItemToggleType.CheckBox, IsChecked = Autostart.IsOn() };
        login.Click += (_, _) =>
        {
            try { Autostart.Set(!Autostart.IsOn()); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { _summary.Text = "Can't change: " + e.Message; }
            login.IsChecked = Autostart.IsOn();
        };
        _tray.Menu = new NativeMenu { Items = { show, login, quit } };
        _tray.Icon = DotIcon(Brushes.Gray);
        TrayIcon.SetIcons(Application.Current!, [_tray]);
        Closed += (_, _) => _tray.Dispose();

        Opened += (_, _) => RestorePosition();
        DispatcherTimer.Run(() => { SavePosition(); _ = Refresh(); return true; }, TimeSpan.FromSeconds(1));
        // Collected also while the view is closed, because Claude Code deletes old logs.
        DispatcherTimer.Run(() => { _ = RefreshStats(); return true; }, TimeSpan.FromMinutes(1));
        _ = Refresh();
        _ = RefreshStats();
    }

    WindowIcon DotIcon(IBrush brush)
    {
        if (_icons.TryGetValue(brush, out var icon)) return icon;
        var dot = new Border { Background = brush, CornerRadius = new(16), Width = 32, Height = 32 };
        dot.Measure(new Size(32, 32));
        dot.Arrange(new Rect(0, 0, 32, 32));
        using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(32, 32));
        bitmap.Render(dot);
        return _icons[brush] = new WindowIcon(bitmap);
    }

    void RestorePosition()
    {
        try
        {
            var parts = File.ReadAllText(PositionFile).Split(' ');
            var saved = new PixelPoint(int.Parse(parts[0]), int.Parse(parts[1]));
            // A monitor that was unplugged must not take the strip with it.
            if (Screens.All.Any(screen => screen.WorkingArea.Contains(saved))) Position = saved;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or OverflowException or IndexOutOfRangeException) { }
        _savedPosition = Position;
    }

    void SavePosition()
    {
        // Nothing to save before the old position was restored, or while hidden.
        if (_savedPosition == null || !IsVisible || Position == _savedPosition) return;
        try
        {
            OwnFile.Write(PositionFile, $"{Position.X} {Position.Y}");
            _savedPosition = Position;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    async Task RefreshStats()
    {
        // The statistics are not thread safe either.
        if (_collecting) return;
        _collecting = true;
        try
        {
            var today = DateOnly.FromDateTime(DateTime.Now);
            var (problem, periods) = await Task.Run(() =>
            {
                string? problem = _usage.Collect(today);
                var prices = Prices.Of(_usage.Summarize(today, 30).Models.Select(m => m.Model));
                return (problem, new[] { ("Today", 1), ("7 days", 7), ("30 days", 30) }.Select(p => (p.Item1, _usage.Summarize(today, p.Item2, prices))).ToList());
            });
            _stats.Children.Clear();
            if (problem != null) _stats.Children.Add(new TextBlock { Text = "Can't save the statistics: " + problem, TextWrapping = TextWrapping.Wrap });
            void Heading(string text) => _stats.Children.Add(new TextBlock { Text = text, FontWeight = FontWeight.Bold, Margin = new(0, 8, 0, 0) });
            // Cost comes in millionths of a dollar. Nothing priced at all is shown as unknown, not as free.
            void Add(string name, Tokens t, Tokens cost) => _stats.Children.Add(Line(Brushes.SteelBlue, name,
                $"{(cost.Total == 0 ? "$ –" : $"${cost.Total / 1e6:0.00}")}  {Amount(t.Total)} tokens  (input {Amount(t.Input)}, output {Amount(t.Output)}, cache write {Amount(t.CacheWrite)}, cache read {Amount(t.CacheRead)})", 0));
            Heading("Cost at API list prices, and tokens");
            foreach (var (name, statistics) in periods) Add(name, statistics.Total, statistics.Cost!.Total);
            var month = periods[^1].Item2;
            Heading("By model, 30 days");
            foreach (var model in month.Models) Add(model.Model, model.Tokens, month.Cost!.Models.First(m => m.Model == model.Model).Tokens);
            Heading("Largest sessions, 30 days");
            foreach (var session in month.Sessions.Take(5))
                Add(session.Title != "" ? session.Title : "Unnamed session", session.Tokens, month.Cost!.Sessions.First(x => x.Id == session.Id).Tokens);
            if (month.Unpriced is { Count: > 0 } unpriced) _stats.Children.Add(new TextBlock { Text = "Not in the cost, price unknown: " + string.Join(", ", unpriced) });
        }
        catch (Exception e)
        {
            _stats.Children.Clear();
            _stats.Children.Add(new TextBlock { Text = "Can't read the statistics: " + e.Message, TextWrapping = TextWrapping.Wrap });
        }
        finally { _collecting = false; }
    }

    static string Amount(long n) => n >= 1_000_000_000 ? $"{n / 1e9:0.0}G" : n >= 1_000_000 ? $"{n / 1e6:0.0}M" : n >= 1000 ? $"{n / 1e3:0.0}k" : $"{n}";

    async Task Refresh()
    {
        // A slow look must not overlap the next one: the reader remembers things and is not thread safe.
        if (_reading) return;
        _reading = true;
        try
        {
            var (look, cpu) = await Task.Run(() => (_reader.Read(), Cpu()));
            Show(look, cpu);
        }
        catch (Exception e) { _summary.Text = $"Can't read: {e.Message}"; }
        finally { _reading = false; }
    }

    // shortcut: macOS and Linux hide other users' processor time, so this is the load of your own processes there.
    double Cpu()
    {
        long now = Stopwatch.GetTimestamp();
        double used = 0;
        var seen = new Dictionary<int, TimeSpan>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    var total = p.TotalProcessorTime;
                    seen[p.Id] = total;
                    if (_cpuTimes.TryGetValue(p.Id, out var before) && total > before) used += (total - before).TotalSeconds;
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            }
        }
        double elapsed = Stopwatch.GetElapsedTime(_cpuAt, now).TotalSeconds;
        _cpuTimes.Clear();
        foreach (var (id, time) in seen) _cpuTimes[id] = time;
        bool first = _cpuAt == 0;
        _cpuAt = now;
        return first ? 0 : Math.Min(100, 100 * used / elapsed / Environment.ProcessorCount);
    }

    void Show(Snapshot look, double cpu)
    {
        var t = look.Totals;
        var memory = GC.GetGCMemoryInfo();
        _blink = !_blink;
        var icon = DotIcon(t.NeedsYou > 0 ? Brushes.Orange : t.Stopped > 0 ? Brushes.Red : t.Working > 0 ? Brushes.LimeGreen : Brushes.Gray);
        if (_tray.Icon != icon) _tray.Icon = icon;
        _bar.Background = t.NeedsYou > 0 && _blink ? Brushes.DarkOrange : Brushes.Transparent;

        _summary.Inlines!.Clear();
        void Dot(int count, IBrush brush)
        {
            if (count > 0) _summary.Inlines.Add(new Run($"● {count}  ") { Foreground = brush });
        }
        Dot(t.NeedsYou, Brushes.Orange);
        Dot(t.Stopped, Brushes.Red);
        Dot(t.Working, Brushes.LimeGreen);
        Dot(t.Agents, Brushes.Gold);
        Dot(t.Idle, Brushes.Gray);
        var first = look.Sessions.FirstOrDefault(s => s.State == SessionState.NeedsYou)
            ?? look.Sessions.FirstOrDefault(s => s.State == SessionState.Stopped);
        _summary.Inlines.Add(new Run($"CPU {cpu:0}%  RAM {100.0 * memory.MemoryLoadBytes / memory.TotalAvailableMemoryBytes:0}%  "));
        _summary.Inlines.Add(new Run(first != null ? $"{first.StatusText}: {first.Name}" : look.Sessions.Count == 0 ? "No sessions" : ""));

        _list.Children.Clear();
        if (look.Problem != null) _list.Children.Add(new TextBlock { Text = look.Problem, TextWrapping = TextWrapping.Wrap });
        foreach (var s in look.Sessions)
        {
            var brush = s.State switch
            {
                SessionState.NeedsYou => Brushes.Orange,
                SessionState.Stopped => Brushes.Red,
                SessionState.Working => Brushes.LimeGreen,
                _ => Brushes.Gray,
            };
            var line = Line(brush, s.Name, $"{s.StatusText} {Age(s.StatusSinceUtc)}  {s.Activity}", 0);
            ToolTip.SetTip(line, s.FolderLabel);
            line.Cursor = new Cursor(StandardCursorType.Hand);
            line.PointerPressed += async (_, _) =>
            {
                string? problem = null;
                if (s.Host != SessionHost.Desktop) problem = await Task.Run(() => Jump.To(s.Pid));
                else
                {
                    try { DesktopApp.Show(s.DesktopId); }
                    catch (System.ComponentModel.Win32Exception e) { problem = e.Message; }
                }
                // A dialog, because the summary line is rewritten every second.
                if (problem != null) await new Window { Title = "Can't go to the session", Width = 420, SizeToContent = SizeToContent.Height, Topmost = true,
                    Content = new TextBlock { Text = problem, Margin = new(12), TextWrapping = TextWrapping.Wrap } }.ShowDialog(this);
            };
            _list.Children.Add(line);
            foreach (var a in s.Agents.Where(a => a.IsRecent(DateTime.UtcNow, KeepEnded)))
            {
                var color = a.State switch
                {
                    AgentState.Running => Brushes.Gold,
                    AgentState.Failed => Brushes.Red,
                    _ => Brushes.Gray,
                };
                _list.Children.Add(Line(color, a.Description, $"{a.State} {Age(a.State == AgentState.Running ? a.StartedUtc : a.LastActivityUtc)}  {a.Activity}", a.Depth));
            }
        }
    }

    static TextBlock Line(IBrush brush, string name, string detail, int depth) => new()
    {
        Margin = new(depth * 16, 0, 0, 0),
        Background = Brushes.Transparent,
        TextTrimming = TextTrimming.CharacterEllipsis,
        Inlines = [new Run("● ") { Foreground = brush }, new Run(name) { FontWeight = FontWeight.SemiBold }, new Run("  " + detail) { Foreground = Brushes.Gray }],
    };

    static string Age(DateTime sinceUtc)
    {
        var t = DateTime.UtcNow - sinceUtc;
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m" : t.TotalMinutes >= 1 ? $"{t.Minutes}m" : $"{Math.Max(0, t.Seconds)}s";
    }
}

// Reads a made-up Claude folder whose session is this very process.
static class SelfTest
{
    public static int Run()
    {
        var folder = Directory.CreateTempSubdirectory("vss-").FullName;
        try
        {
            using var me = Process.GetCurrentProcess();
            var start = me.StartTime.ToUniversalTime();
            string Stamp(DateTime t) => OperatingSystem.IsWindows()
                ? t.ToFileTimeUtc().ToString()
                : t.ToString("ddd MMM d HH:mm:ss yyyy", System.Globalization.CultureInfo.InvariantCulture);
            Directory.CreateDirectory(Path.Combine(folder, "sessions"));
            Snapshot Read(string procStart)
            {
                File.WriteAllText(Path.Combine(folder, "sessions", $"{me.Id}.json"), JsonSerializer.Serialize(new
                {
                    pid = me.Id, sessionId = "test", cwd = "/work/demo", status = "waiting", waitingFor = "permission prompt", procStart,
                }));
                return new ClaudeReader(folder, _ => new Dictionary<int, IntPtr>()).Read();
            }
            var live = Read(Stamp(start));
            Check(live.Sessions is [{ Name: "demo", StatusText: "Needs approval" }], "a running session is listed");
            Check(Read(Stamp(start.AddHours(-1))).Sessions.Count == 0, "a reused process number is not listed");
            var today = DateOnly.FromDateTime(DateTime.Now);
            var project = Directory.CreateDirectory(Path.Combine(folder, "projects", "demo")).FullName;
            // The same message on two lines, as Claude Code writes it, counts once.
            var message = JsonSerializer.Serialize(new
            {
                type = "assistant", timestamp = DateTime.UtcNow.ToString("o"),
                message = new { id = "m1", model = "claude-test-1", usage = new { input_tokens = 10, output_tokens = 5 } },
            });
            File.WriteAllText(Path.Combine(project, "test.jsonl"), message + "\n" + message + "\n");
            var store = Path.Combine(folder, "store");
            var usage = new UsageStats(folder, store);
            Check(usage.Collect(today) == null && usage.Summarize(today, 1).Total.Total == 15, "tokens are counted once");
            File.Delete(Path.Combine(project, "test.jsonl"));
            var later = new UsageStats(folder, store);
            later.Collect(today);
            Check(later.Summarize(today, 1).Total.Total == 15, "tokens are kept after the log is deleted");
            var priced = Prices.Of(["claude-opus-5-5-20260101", "claude-test-1"]);
            Check(priced.Count == 1 && priced.Values.Single().Input == 4, "prices are found by model name");
            Check(Jump.To(-1) != null, "a missing session is reported");
            if (!OperatingSystem.IsWindows())
            {
                Autostart.Set(true, folder);
                Check(File.ReadAllText(Autostart.FileIn(folder)).Contains(Environment.ProcessPath!), "autostart names this program");
                if (OperatingSystem.IsMacOS())
                {
                    using var lint = Process.Start("plutil", ["-lint", "-s", Autostart.FileIn(folder)]);
                    lint.WaitForExit();
                    Check(lint.ExitCode == 0, "the autostart file is valid");
                }
                Autostart.Set(false, folder);
                Check(!File.Exists(Autostart.FileIn(folder)), "autostart is removed");
            }
            Console.WriteLine("Self test passed.");
            return 0;
        }
        finally { Directory.Delete(folder, true); }
    }

    static void Check(bool ok, string what)
    {
        if (!ok) throw new Exception("Self test failed: " + what);
    }
}
