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

    public Strip()
    {
        Title = "Vital Signs Strip";
        Width = 640;
        SizeToContent = SizeToContent.Height;
        Topmost = true;
        CanResize = false;
        WindowDecorations = WindowDecorations.BorderOnly;

        var toggle = new Button { Content = "▾" };
        var close = new Button { Content = "✕" };
        var row = new DockPanel { Margin = new(8, 4) };
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(toggle, Dock.Right);
        row.Children.Add(close);
        row.Children.Add(toggle);
        row.Children.Add(_summary);
        _bar = new Border { Child = row, Background = Brushes.Transparent };
        _scroll = new ScrollViewer { Content = _list, MaxHeight = 500, IsVisible = false };

        close.Click += (_, _) => Close();
        toggle.Click += (_, _) =>
        {
            _scroll.IsVisible = !_scroll.IsVisible;
            toggle.Content = _scroll.IsVisible ? "▴" : "▾";
        };
        _bar.PointerPressed += (_, e) => BeginMoveDrag(e);
        Content = new StackPanel { Children = { _bar, _scroll } };

        DispatcherTimer.Run(() => { _ = Refresh(); return true; }, TimeSpan.FromSeconds(1));
        _ = Refresh();
    }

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
            // Only the desktop app has a link to a session; terminals would need code of their own for each system.
            if (s.Host == SessionHost.Desktop)
            {
                line.Cursor = new Cursor(StandardCursorType.Hand);
                line.PointerPressed += (_, _) =>
                {
                    try { DesktopApp.Show(s.DesktopId); }
                    catch (System.ComponentModel.Win32Exception e) { _summary.Text = $"Can't open: {e.Message}"; }
                };
            }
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
