// The extensions view: lists the skills, agents, plugins or MCP servers (found by SkillReader, AgentReader, PluginReader and
// McpReader) in groups, and changes their setting through SkillSwitch if the user allowed that. It reads when it opens, on Refresh and after a switch, and
// otherwise does nothing.
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using VitalSignsStrip.Core;

namespace VitalSignsStrip;

// The view itself. Below it are the two kinds of lines in its list.
public partial class SkillsView : UserControl
{
    private static readonly string SettingsFile = Path.Combine(ClaudeReader.DefaultFolder, "settings.json");
    // The copy of Claude Code's settings from before the last switch, in the app's own folder.
    private static readonly string CopyOfSettings = Path.Combine(Product.Folder, "claude-settings-before-switch.json");
    // The same for the last change in a folder's own settings.
    private static readonly string CopyOfFolderSettings = Path.Combine(Product.Folder, "claude-folder-settings-before-switch.json");

    // Which of the four is listed, and what Claude Code last said about its plugins, or nothing if it was not asked yet.
    private ExtensionKind _kind;
    private IReadOnlyList<ToldPlugin>? _told;
    // True while Claude Code is asked, whether it should be asked again, and whether the last question failed.
    private bool _asking, _askAgain = true, _askFailed;
    // Whether the token numbers are being asked for, and whether the list changed meanwhile.
    private bool _learning, _learnAgain;
    // How often the servers were called, as long as that is known, and whether it is being counted or should be counted again.
    private ServerCalls? _calls;
    private bool _counting, _countAgain;
    // What Claude Code said about the connections of the servers since the user clicked "Check connections", or nothing.
    private IReadOnlyDictionary<string, string>? _checked;
    private bool _checking;

    // The folder whose settings are shown and changed, or none for all projects.
    private string? _folder;
    // The folders to choose from: those of open sessions with the names of the sessions, then those used recently.
    private List<(string Folder, string Sessions)> _folders = [];
    // Whether Git would include the settings of the chosen folder in a commit.
    private bool _couldBeCommitted;

    private SkillReport? _report;
    private List<SkillRow> _rows = [];
    // The groups that the user closed. They stay closed until the app ends.
    private readonly HashSet<string> _closed = [];
    // True while a look or a switch is under way, and whether another look was asked for meanwhile.
    private bool _busy, _again;
    // A click on a setting that came while the view was still reading or saving. It is carried out right afterwards.
    private (SkillRow Row, SkillState? State)? _next;
    // Whether the next look builds the list anew, so that skills switched since then go to where they belong.
    private bool _anew;

    // Shows a message at the bottom of the window.
    public Action<string>? Say { get; set; }
    // Told when another of the four or another folder is shown, so that the window's title and bottom line follow.
    public Action? KindChanged { get; set; }
    public ExtensionKind Kind => _kind;
    // The name on the button of what is listed.
    public string KindName => _kind == ExtensionKind.Servers ? "MCP" : _kind.ToString();
    // Counts the calls of the MCP servers in Claude Code's logs.
    public Func<Task<ServerCalls?>>? CountCalls { get; set; }
    // The folders of the open sessions, each with the name of its session.
    public Func<IReadOnlyList<(string Folder, string Session)>>? OpenFolders { get; set; }

    // Prepares the view: what happens when it opens or closes, gets another width, or the setting for switching changes.
    public SkillsView()
    {
        InitializeComponent();
        // It always opens with the skills, without a search, like the process list, and for all projects, so that nobody
        // changes one folder by accident.
        IsVisibleChanged += (_, _) =>
        {
            _visible = IsVisible;
            // Behind the settings, everything stays as chosen; afterwards it is only read again.
            if (IsCovered) { if (IsVisible) Look(); return; }
            if (IsVisible) { SetKind(ExtensionKind.Skills); Choose(null); }
            else ClearSearch();
        };
        // The four states stand side by side if there is room beside the names, else they are in a menu.
        SizeChanged += (_, _) => FitWidth();
        // The choices come and go with the setting.
        Settings.Current.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Settings.SwitchSkills)) foreach (var row in _rows) row.Update(row.Skill);
            if (e.PropertyName == nameof(Settings.FontSize)) FitWidth();
            // Another author, other things of one's own.
            if (e.PropertyName == nameof(Settings.AuthorName) && _report != null) Look();
        };
    }

    // The four buttons at the top.
    private void KindClicked(object sender, RoutedEventArgs e)
    {
        var wanted = (ExtensionKind)((ToggleButton)sender).Tag;
        bool other = wanted != _kind;
        SetKind(wanted);
        if (!other) return;
        // A message about the list before would be out of place.
        Say?.Invoke("");
        LookAnew();
    }

    // Lists another of the four from now on. The chosen folder stays; the search and the choice of on and off start anew.
    private void SetKind(ExtensionKind kind)
    {
        bool other = kind != _kind;
        _kind = kind;
        foreach (var button in new[] { ShowSkills, ShowAgents, ShowPlugins, ShowServers }) button.IsChecked = (ExtensionKind)button.Tag == kind;
        Meaning.ToolTip = MeaningOf(kind);
        System.Windows.Automation.AutomationProperties.SetHelpText(Meaning, MeaningOf(kind));
        if (!other) return;
        _next = null;
        (_report, _rows, List.ItemsSource) = (null, [], null);
        (_askAgain, _countAgain, _checked) = (true, true, null);
        CheckServers.Visibility = kind == ExtensionKind.Servers ? Visibility.Visible : Visibility.Collapsed;
        foreach (var button in new[] { ShowAll, ShowOn, ShowOff }) { button.IsChecked = button == ShowAll; button.Content = button.Tag; }
        ClearSearch();
        Note.Visibility = Visibility.Collapsed;
        System.Windows.Automation.AutomationProperties.SetName(List, KindName);
        FitWidth();
        KindChanged?.Invoke();
    }

    // What the settings mean, for the one icon below the four buttons. The notes of the single lines don't repeat it.
    private static string MeaningOf(ExtensionKind kind) => kind switch
    {
        ExtensionKind.Agents => "On: Claude can start the agent.\nOff: a rule in Claude Code's settings keeps Claude from starting it. A folder can switch an agent off, but not on again.",
        ExtensionKind.Plugins => "On: the plugin's skills, agents, servers and what it does by itself can be used.\nOff: nothing in it is loaded.\nOpen sessions follow after /reload-plugins or a restart.",
        ExtensionKind.Servers => "On: Claude can use the server's tools.\nOff: sessions don't connect to the server, and don't start it on this PC. A folder can switch a server off, but not on again.\nThis counts for new sessions. Open ones keep their servers until they end.",
        _ => "On: Claude can use the skill by itself, and you can type its name.\nName only: as On, but Claude doesn't see the description.\nTyped only: starts only when you type its name.\nOff: neither Claude nor you can use it.",
    };

    // The kind in a sentence, such as "skills".
    private string Things => _kind == ExtensionKind.Servers ? "MCP servers" : _kind.ToString().ToLowerInvariant();

    // Decides between the two forms of the choice. Larger text needs more room.
    private void FitWidth()
    {
        // The four buttons stand beside the folder if there is room, else in a line of their own below it.
        double scale = Settings.Current.FontSize / Settings.NormalFont;
        // Their margins don't shrink with small text, so they always need at least 595.
        bool beside = ActualWidth >= Math.Max(595, 675 * scale);
        DockPanel.SetDock(Kinds, beside ? Dock.Right : Dock.Bottom);
        Kinds.HorizontalAlignment = beside ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        Kinds.Margin = beside ? new Thickness(16, 0, 0, 0) : new Thickness(0, 10, 0, 0);
        // The words beside the icon that explains the settings; without room for them, the icon stands alone. The MCP servers have a button more.
        MeaningWords.Visibility = ActualWidth >= (_kind == ExtensionKind.Servers ? 860 : 760) * scale ? Visibility.Visible : Visibility.Collapsed;
        // A long path loses its beginning, not its end, and the arrow stays visible.
        Place.Content = $"{(_folder == null ? "All projects" : SkillRow.Short(_folder, (int)((ActualWidth - 160 - (beside ? 405 * scale : 0)) / (FontSize * 0.5))))}  ▾";
        bool wide = ActualWidth >= ((_folder == null ? 660 : 730) - (_kind == ExtensionKind.Skills ? 0 : 160)) * scale;
        if (wide == SkillRow.Wide) return;
        SkillRow.Wide = wide;
        foreach (var row in _rows) row.Update(row.Skill);
    }

    // Reads everything again, in the background.
    private async void Look()
    {
        if (_busy) { _again = true; return; }
        _busy = true;
        if (_report == null) Waiting.Text = $"Looking for {Things}";
        try
        {
            do
            {
                _again = false;
                var (folder, kind, told, calls, wrong) = (_folder, _kind, _told, _calls, _checked);
                var open = OpenFolders?.Invoke() ?? [];
                string me = Settings.Current.AuthorName;
                var (folders, report, exposed) = await Task.Run(() =>
                {
                    var all = Folders(open);
                    var others = all.Select(f => f.Folder).ToList();
                    var found = kind switch
                    {
                        ExtensionKind.Agents => AgentReader.Read(ClaudeReader.DefaultFolder, folder, others),
                        ExtensionKind.Plugins => PluginReader.Read(ClaudeReader.DefaultFolder, folder, others, told),
                        ExtensionKind.Servers => McpReader.Read(ClaudeReader.DefaultFolder, folder, others, calls, wrong, RunningServers.Now(ClaudeReader.DefaultFolder)),
                        _ => SkillReader.Read(ClaudeReader.DefaultFolder, folder, others),
                    };
                    return (all, found.ForAuthor(me), folder != null && SkillFolders.CouldBeCommitted(folder));
                });
                // Meanwhile the user may have chosen something else; then this look is already out of date.
                if (folder != _folder || kind != _kind) { _again = true; continue; }
                (_folders, _couldBeCommitted) = (folders, exposed);
                Take(report);
            } while (_again);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say?.Invoke($"The {Things} could not be read just now. Try Refresh. (Details: {e.Message})");
        }
        finally { _busy = false; }
        DoNext();
        if (_kind == ExtensionKind.Servers && _countAgain) Count();
        if (_kind != ExtensionKind.Plugins) return;
        // The token numbers are asked for only now that the list is complete, else plugins that only Claude Code names would be left out.
        if (_askAgain) AskClaudeCode(); else LearnCosts();
    }

    // Carries out the click that had to wait, unless its line is no longer there.
    private void DoNext()
    {
        if (_next is not { } next) return;
        _next = null;
        if (_rows.Contains(next.Row)) Switch(next.Row, next.State);
    }

    // Asks Claude Code itself for what the files don't say: the plugins built into it, and problems. That takes some seconds, so
    // the list is shown before and completed afterwards. It costs no tokens.
    private async void AskClaudeCode()
    {
        if (_asking) return;
        _asking = true;
        try
        {
            while (_askAgain && IsVisible && _kind == ExtensionKind.Plugins)
            {
                _askAgain = false;
                var told = await ClaudePlugins.ListAsync();
                _askFailed = told == null;
                _told = told ?? _told;
                if (!IsVisible || _kind != ExtensionKind.Plugins) break;
                Look();
            }
        }
        finally { _asking = false; }
    }

    // Asks Claude Code how many tokens each listed plugin adds to a session. The numbers come one after the other, and this
    // stops when the user looks at something else. Known answers are not asked for again.
    private async void LearnCosts()
    {
        // If the list changes meanwhile, it is gone through once more.
        if (_learning) { _learnAgain = true; return; }
        _learning = true;
        try
        {
            do
            {
                _learnAgain = false;
                var plugins = _rows.Select(r => r.Skill).ToList();
                bool learned = await ClaudePlugins.LearnCostsAsync(plugins, () => _kind == ExtensionKind.Plugins && _visible);
                if (learned && _kind == ExtensionKind.Plugins) foreach (var row in _rows) row.Update(row.Skill);
            } while (_learnAgain && _kind == ExtensionKind.Plugins && _visible);
        }
        finally { _learning = false; }
    }

    // Counts how often each server was called. That can take some seconds, so the list is shown before and completed afterwards.
    private async void Count()
    {
        if (_counting || CountCalls == null) return;
        _counting = true;
        try
        {
            _countAgain = false;
            _calls = await CountCalls() ?? _calls;
        }
        finally { _counting = false; }
        if (IsVisible && _kind == ExtensionKind.Servers) Look();
    }

    // The button "Check connections": Claude Code connects to every server once. It does that as for a session in the chosen folder. For
    // all projects, the folder of a session is taken, because Claude Code only starts servers in folders the user has trusted.
    private async void CheckClicked(object sender, RoutedEventArgs e)
    {
        if (_checking) return;
        string? chosen = _folder;
        string folder = chosen ?? _folders.Select(f => f.Folder).FirstOrDefault() ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!Directory.Exists(folder)) { Say?.Invoke($"{folder} is no longer there. Choose another folder."); return; }
        _checking = true;
        CheckServers.Content = "Checking …";
        IReadOnlyDictionary<string, string>? answer;
        try { answer = await McpCheck.AskAsync(folder); }
        finally { _checking = false; CheckServers.Content = "Check connections"; }
        // Meanwhile the user may have gone elsewhere.
        if (!IsVisible || _kind != ExtensionKind.Servers || chosen != _folder) return;
        if (answer == null) { Say?.Invoke("Claude Code did not answer, so the connections could not be checked. Check that Claude Code is installed, then try again."); return; }
        _checked = answer;
        Look();
        int wrong = answer.Values.Count(v => v != "");
        Say?.Invoke(answer.Count == 0 ? "Claude Code named no server that could be checked."
            : wrong == 0 ? $"All {answer.Count} servers that Claude Code checked are connected. It doesn't check those built into it." : $"{wrong} of {answer.Count} servers have a problem. Orange words below their names say what it is.");
    }

    // Whether the view is open, for the questions that run in the background.
    private volatile bool _visible;
    // Whether the view disappears or comes back only because of the settings page. Set by the window.
    public bool IsCovered { get; set; }

    // The folders to choose from, each once. One that is gone can't be changed, so it is left out.
    private static List<(string Folder, string Sessions)> Folders(IReadOnlyList<(string Folder, string Session)> open)
    {
        var found = open.GroupBy(o => o.Folder.TrimEnd('\\', '/'), o => o.Session, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Folder: g.Key.EndsWith(':') ? g.Key + "\\" : g.Key, Sessions: string.Join(", ", g.Distinct()))).Where(f => Directory.Exists(f.Folder)).ToList();
        foreach (string folder in SessionStarter.RecentFolders(ClaudeReader.DefaultFolder, most: 12))
            if (!found.Any(f => f.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase))) found.Add((folder, ""));
        return found;
    }

    // Shows and changes the settings of one folder from now on, or with none those for all projects.
    private void Choose(string? folder)
    {
        // A click that still waits was meant for the folder shown before.
        _next = null;
        // What was checked was meant for it, too, and so was the message about it.
        _checked = null;
        Say?.Invoke("");
        _folder = folder;
        SkillRow.InFolder = folder != null;
        Place.ToolTip = (folder == null ? "" : folder + "\n") + "Choose all projects, or a folder of an open or recent session";
        FitWidth();
        KindChanged?.Invoke();
        LookAnew();
    }

    // The list of folders, in the style of the app's other menus.
    private void PlaceClicked(object sender, RoutedEventArgs e)
    {
        string Detail(string folder, string sessions)
        {
            int own = _report?.Own.GetValueOrDefault(folder) ?? 0;
            string settings = own == 0 ? "" : own == 1 ? "1 own setting" : $"{own} own settings";
            return string.Join(" · ", new[] { settings, sessions.Length > 60 ? sessions[..59] + "…" : sessions, folder.Equals(_folder, StringComparison.OrdinalIgnoreCase) ? "✓" : "" }.Where(t => t != ""));
        }
        var items = new List<MenuItem> { MainWindow.MenuEntry("All projects", _folder == null ? "✓" : "", () => Choose(null)) };
        foreach (var (folder, sessions) in _folders) items.Add(MainWindow.MenuEntry(folder, Detail(folder, sessions), () => Choose(folder)));
        new ContextMenu { PlacementTarget = Place, Placement = PlacementMode.Bottom, ItemsSource = items }.IsOpen = true;
    }

    // Takes over what was read. If the same ones are there as before, only their states change, so that the list, the place
    // in it and the keyboard stay, and one just switched off does not vanish from under the mouse.
    private void Take(SkillReport report)
    {
        _report = report;
        if (!_anew && _rows.Count == report.Skills.Count && _rows.Zip(report.Skills).All(p => p.First.IsSame(p.Second)))
        {
            foreach (var (row, skill) in _rows.Zip(report.Skills)) row.Update(skill);
            ShowTotals();
            foreach (var group in (List.ItemsSource as IEnumerable<object> ?? []).OfType<SkillGroupRow>()) group.Count(_rows);
            return;
        }
        _anew = false;
        _rows = report.Skills.Select(s => new SkillRow(s)).ToList();
        ShowTotals();
        Fill();
    }

    // Writes the numbers on the three filter buttons, and what could not be read.
    private void ShowTotals()
    {
        int on = _rows.Count(r => r.IsOn);
        ShowAll.Content = $"All {_rows.Count}";
        ShowOn.Content = $"On {on}";
        ShowOff.Content = $"Off {_rows.Count - on}";
        var notes = _report!.Problems.ToList();
        if (_kind == ExtensionKind.Plugins && _askFailed)
            notes.Add("Claude Code did not answer, so the plugins built into it can be missing here. Check that Claude Code is installed, then click Refresh.");
        if (_couldBeCommitted && Settings.Current.SwitchSkills)
            notes.Add("Git does not ignore .claude/settings.local.json in this folder, so your settings here could be committed by accident. To keep them to yourself, add that line to .gitignore.");
        Note.Text = string.Join("\n", notes);
        Note.Visibility = Note.Text == "" ? Visibility.Collapsed : Visibility.Visible;
    }

    // Puts what is wanted into the list, below the headings of their groups.
    private void Fill()
    {
        string sought = Search.Text.Trim();
        var lines = new List<object>();
        foreach (var group in _rows.Where(r => (ShowAll.IsChecked == true || r.IsOn == (ShowOn.IsChecked == true)) && r.Matches(sought)).GroupBy(r => r.GroupKey))
        {
            // While something is sought, every group is open, or results could be missed.
            bool open = sought != "" || !_closed.Contains(group.Key);
            var heading = new SkillGroupRow(group.First().Skill, group.ToList(), open, _report?.BuiltInFrom);
            heading.Count(_rows);
            lines.Add(heading);
            if (open) lines.AddRange(group);
        }
        List.ItemsSource = lines;
        Waiting.Text = lines.Count > 0 ? "" : _rows.Count > 0 ? $"None of the {Things} fits. Choose All or empty the search field."
            : _kind == ExtensionKind.Plugins ? "No plugins were found. In Claude Code, /plugin installs them."
            : _kind == ExtensionKind.Servers ? "No MCP servers were found. The command \"claude mcp add\" sets one up."
            : $"No {Things} were found. Claude Code keeps them in the folder .claude\\{Things} of your user folder.";
    }

    // The text for the bottom of the window.
    public string Summary => !Settings.Current.SwitchSkills
        ? _folder != null ? "As it is for sessions started in this folder, not in folders inside it."
            : $"To switch {Things} on and off here, tick \"Switch extensions on and off\" in the settings."
        : (_folder == null, _kind) switch
        {
            (true, ExtensionKind.Agents) => "For all projects. A folder can only switch more agents off.",
            (true, ExtensionKind.Plugins) => "For all projects. Open sessions follow after /reload-plugins.",
            (true, ExtensionKind.Servers) => "For all projects, from the next session on. Open ones keep their servers.",
            (true, _) => "For all projects. A folder with its own setting keeps it.",
            (false, ExtensionKind.Servers) => "For new sessions started in this folder, not in folders inside it. Outlined: not switched off here.",
            (false, ExtensionKind.Agents) => "For sessions started in this folder, not in folders inside it. Outlined: not switched off here.",
            _ => "For sessions started in this folder, not in folders inside it. Outlined: as in all projects.",
        };

    // Empties the search field. Returns whether there was something in it.
    public bool ClearSearch()
    {
        if (Search.Text == "") return false;
        Search.Text = "";
        return true;
    }

    // A letter was typed in the search field, or it was emptied: lists what matches.
    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = Search.Text == "" ? Visibility.Visible : Visibility.Collapsed;
        Fill();
    }

    // One of these buttons is always pressed.
    private void FilterClicked(object sender, RoutedEventArgs e)
    {
        foreach (var button in new[] { ShowAll, ShowOn, ShowOff }) button.IsChecked = button == sender;
        Fill();
    }

    // The Refresh button: reads everything again, also asks Claude Code again about its plugins, and counts the calls of servers again.
    private void RefreshClicked(object sender, RoutedEventArgs e)
    {
        (_askAgain, _countAgain, _checked) = (true, true, null);
        LookAnew();
    }

    // Reads again and builds the list anew, so that what was switched meanwhile goes to where it belongs.
    private void LookAnew()
    {
        _anew = true;
        Look();
    }

    // Opens or closes a group. The list is filled again, so the keyboard is given back to the heading.
    private void GroupClicked(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        if (button.DataContext is not SkillGroupRow heading) return;
        bool hadKeyboard = button.IsKeyboardFocused;
        if (!_closed.Remove(heading.Key)) _closed.Add(heading.Key);
        var scroll = (ScrollViewer)List.Template.FindName("Scroll", List);
        double place = scroll.VerticalOffset;
        Fill();
        List.UpdateLayout();
        scroll.ScrollToVerticalOffset(place);
        List.UpdateLayout();
        if (hadKeyboard) FocusLine(List.Items.Cast<object>().ToList().FindIndex(i => i is SkillGroupRow g && g.Key == heading.Key));
    }

    // The keyboard in the list: up and down, by a line, a page or to an end, and left and right to close and open a group.
    private void ListKeyPressed(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || e.OriginalSource is not FrameworkElement at) return;
        int now = List.Items.IndexOf(at.DataContext);
        if (now < 0) return;
        if (e.Key is Key.Left or Key.Right)
        {
            if (at is not Button { DataContext: SkillGroupRow heading } button) return;
            if (heading.IsOpen == (e.Key == Key.Left)) GroupClicked(button, e);
        }
        else
        {
            int next = e.Key switch
            {
                Key.Up => now - 1,
                Key.Down => now + 1,
                Key.PageUp => now - 10,
                Key.PageDown => now + 10,
                Key.Home => 0,
                Key.End => List.Items.Count - 1,
                _ => -2,
            };
            if (next == -2 && e.Key != Key.PageUp) return;
            FocusLine(Math.Clamp(next, 0, List.Items.Count - 1));
        }
        e.Handled = true;
    }

    // Gives the keyboard to a line of the list. A line out of view first has to be made by scrolling to it.
    private void FocusLine(int index)
    {
        if (index < 0) return;
        ((VirtualizingPanel)System.Windows.Media.VisualTreeHelper.GetChild(Presenter(), 0)).BringIndexIntoViewPublic(index);
        List.UpdateLayout();
        if (List.ItemContainerGenerator.ContainerFromIndex(index) is ContentPresenter line && System.Windows.Media.VisualTreeHelper.GetChildrenCount(line) > 0)
            (System.Windows.Media.VisualTreeHelper.GetChild(line, 0) as UIElement)?.Focus();
    }

    // The part of the list that holds its lines.
    private ItemsPresenter Presenter() => (ItemsPresenter)((ScrollViewer)List.Template.FindName("Scroll", List)).Content;

    // ---------- Switching ----------

    // A click on one of the settings that stand side by side in a line.
    private void PartClicked(object sender, RoutedEventArgs e)
    {
        var button = (ToggleButton)sender;
        if (button.DataContext is not SkillRow row) return;
        var wanted = (SkillState)button.Tag;
        // The click has already changed how the button looks. It should show what is true, so it follows the result instead.
        button.SetCurrentValue(ToggleButton.IsCheckedProperty, row.Skill.Setting == wanted);
        Switch(row, wanted);
    }

    // In a narrow window the settings are in a menu, which this button opens.
    private void ListClicked(object sender, RoutedEventArgs e) => OpenMenu((FrameworkElement)sender, PlacementMode.Bottom);

    // Reset: takes away the folder's own setting, so that the one for all projects counts again.
    private void ResetClicked(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is SkillRow row) Switch(row, null);
    }

    // WARNING: changes Claude Code's settings file, one entry of it, after the user clicked: the general one or, with a folder
    // chosen, the user's own of that folder. SkillSwitch.cs says how the rest is protected. No state takes the entry away.
    private async void Switch(SkillRow row, SkillState? state)
    {
        // Of several quick clicks the last one counts.
        if (_busy) { _next = (row, state); return; }
        // An agent or server has no "on" of its own in a folder, only the absence of "off".
        if (!row.HasSwitch || state == row.Skill.Setting && (_folder == null || row.Skill.IsOwn || row.OnlyBlocked)) return;
        string? folder = _folder;
        string file = folder == null ? SettingsFile : SkillFolders.OwnFile(folder);
        // A folder that was deleted meanwhile must not come back with only this file in it.
        if (folder != null && !Directory.Exists(folder)) { Say?.Invoke($"{folder} is no longer there. Choose another folder."); return; }
        _busy = true;
        var (kind, keys) = (row.Skill.Kind, row.Skill.Keys);
        try
        {
            await Task.Run(() => SkillSwitch.Set(file, folder == null ? CopyOfSettings : CopyOfFolderSettings, text => kind switch
            {
                ExtensionKind.Agents => SkillSwitch.ChangeAgent(text, keys[0], blocked: state == SkillState.Off),
                ExtensionKind.Servers => SkillSwitch.ChangeServer(text, keys[0], blocked: state == SkillState.Off),
                ExtensionKind.Plugins => SkillSwitch.ChangePlugin(text, keys[0], state == null ? null : state == SkillState.On),
                _ => SkillSwitch.Change(text, keys, state, inFolder: folder != null),
            }));
        }
        catch (JsonException)
        {
            Say?.Invoke($"{row.Name} was not changed, because Claude Code's settings file is damaged or has an unexpected form. Check {file}.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say?.Invoke($"{row.Name} was not changed, because Claude Code's settings file is in use or can't be written. Please try again. (Details: {e.Message})");
        }
        finally { _busy = false; }
        Look();
    }

    // Space (not Enter, which is pressed by accident more easily) on a line goes on to the next of the possible states, and from the last to the first.
    private void RowKeyPressed(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource != sender || e.Key != Key.Space || ((FrameworkElement)sender).DataContext is not SkillRow { HasSwitch: true } row) return;
        Switch(row, row.Options[(Array.FindIndex(row.Options, o => o.State == row.Skill.Setting) + 1) % row.Options.Length].State);
        e.Handled = true;
    }

    // ---------- The menu of a line ----------

    // A right click on a line opens its menu at the mouse.
    private void RowRightClicked(object sender, MouseButtonEventArgs e)
    {
        OpenMenu((FrameworkElement)sender, PlacementMode.MousePoint);
        e.Handled = true;
    }

    // The menu key, or Shift+F10. The mouse gets here too, but with a place, and has its own method above.
    private void RowMenuAsked(object sender, ContextMenuEventArgs e)
    {
        if (e.CursorLeft >= 0) return;
        OpenMenu((FrameworkElement)sender, PlacementMode.Bottom);
        e.Handled = true;
    }

    // Offers the folder of the skill, agent, plugin or server and, if it can be switched, the states it can have.
    private void OpenMenu(FrameworkElement line, PlacementMode place)
    {
        if (line.DataContext is not SkillRow row) return;
        var items = new List<MenuItem>();
        if (row.HasSwitch)
            foreach (var (state, text, meaning) in row.Options)
                items.Add(MainWindow.MenuEntry(text, row.Skill.Setting == state ? $"{meaning}  ✓" : meaning, () => Switch(row, state)));
        if (row.HasSwitch && row.CanReset) items.Add(MainWindow.MenuEntry("Reset", $"to the setting for all projects: {SkillRow.NameOf(row.Skill.Inherited)}", () => Switch(row, null)));
        if (row.Skill.File is { } file) items.Add(MainWindow.MenuEntry("Open folder", "", () => OpenFolder(file)));
        if (items.Count > 0) new ContextMenu { PlacementTarget = line, Placement = place, ItemsSource = items }.IsOpen = true;
    }

    // Shows the file in Explorer. Nothing is opened or run.
    private void OpenFolder(string file)
    {
        if (!File.Exists(file)) { Say?.Invoke("This file is no longer there. Click Refresh."); return; }
        try { Process.Start("explorer.exe", $"/select,\"{file}\"")?.Dispose(); }
        catch (Win32Exception e) { Say?.Invoke($"The folder could not be opened. It is {Path.GetDirectoryName(file)}. (Details: {e.Message})"); }
    }
}

// The heading of a group. The first of its members tells which group it is.
public sealed class SkillGroupRow(Skill first, List<SkillRow> listed, bool open, DateTime? builtInFrom) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Key { get; } = KeyOf(first);
    // Plugins of others are grouped by the marketplace they came from.
    public static string KeyOf(Skill s) => $"{s.Kind} {s.Group} {(s.Group == SkillGroup.Plugin ? s.Market : "")}";
    public bool IsOpen => open;
    public string Arrow => open ? "\uE70D" : "\uE76C";
    public string Counts { get; private set; } = "";
    public string Title => first.Group switch
    {
        SkillGroup.Mine => "Created by me",
        SkillGroup.Copied => "Copied from others",
        SkillGroup.Added => "Added for all projects",
        SkillGroup.Unknown => "Origin not recorded",
        SkillGroup.Plugin => first.Kind != ExtensionKind.Plugins ? "From plugins" : first.Market == "" ? "Installed" : $"From {first.Market}",
        SkillGroup.Synced => "From my claude.ai account",
        SkillGroup.Local => first.Kind == ExtensionKind.Servers ? "Added for this folder" : "Loaded from a folder",
        _ => "Built into Claude Code",
    };
    // How the group is recognised, and where its members are switched.
    public string Tip => (first.Kind, first.Group) switch
    {
        (_, SkillGroup.Mine) => MineTip,
        (ExtensionKind.Agents, SkillGroup.Copied) => "Agents whose metadata names another author or source" + NameMissing,
        (ExtensionKind.Agents, SkillGroup.Unknown) => "Agents without an author or source in their metadata. Add one to their file to see them in another group.",
        (ExtensionKind.Agents, SkillGroup.Plugin) => "These came with plugins. Each can be switched by itself while its plugin is on.",
        (ExtensionKind.Agents, _) => "Claude Code names them in the logs of sessions. This is the list of the newest ones" + Since + ", so it can be incomplete or slightly out of date.",
        (ExtensionKind.Plugins, SkillGroup.Plugin) => $"Plugins installed from the marketplace {first.Market}. Switching a plugin off also switches off its skills, agents, servers and what it does by itself.",
        (ExtensionKind.Plugins, SkillGroup.Synced) => "These are switched on claude.ai",
        (ExtensionKind.Plugins, SkillGroup.Local) => "These are not installed, but loaded from a folder on this PC",
        (ExtensionKind.Plugins, _) => "Parts of Claude Code itself that can be switched like plugins. They have no files.",
        (ExtensionKind.Servers, SkillGroup.Added) => "Servers in Claude Code's list for all projects. They get there with \"claude mcp add --scope user\", or by a setup program.",
        (ExtensionKind.Servers, SkillGroup.Unknown) => "Servers of recent sessions, or blocked ones, that were not added for all projects",
        (ExtensionKind.Servers, SkillGroup.Plugin) => "These came with plugins. Each can be switched by itself while its plugin is on.",
        (ExtensionKind.Servers, SkillGroup.Synced) => "Connectors that are set up on claude.ai. Switching one here changes nothing there.",
        (ExtensionKind.Servers, SkillGroup.Local) => "Servers that only this project has: from its file .mcp.json, or added for you alone with \"claude mcp add\"",
        (ExtensionKind.Servers, _) => "Parts of Claude Code itself, as named in the logs of the newest sessions" + Since + ". The list can be incomplete.",
        (_, SkillGroup.Copied) => "Skills whose metadata names another author or source" + NameMissing,
        (_, SkillGroup.Unknown) => "Skills without an author or source in their metadata. Add one to SKILL.md to see them in another group.",
        (_, SkillGroup.Plugin) => "A plugin is switched as a whole. Choose Plugins at the top.",
        (_, SkillGroup.Synced) => "These are switched on claude.ai",
        _ => "Claude Code names them in the log of a session. This is the list of the newest session" + Since + ", so it can be incomplete or slightly out of date.",
    };
    // What makes something the user's own. In a plugin of the user, everything without another author is.
    private string MineTip => $"The author in their metadata, or in that of the plugin they came with, is {Settings.Current.AuthorName.Trim()}, the author name in the settings."
        + (first.Kind == ExtensionKind.Skills ? " Skills of a plugin are switched with the plugin." : "");
    // Without a name in the settings, the user's own are among those of others.
    private static string NameMissing => Settings.Current.AuthorName.Trim() == "" ? ". Enter your author name in the settings to see your own under \"Created by me\"." : "";
    private string Since => builtInFrom is { } from ? $", started on {from.ToString("d MMMM", System.Globalization.CultureInfo.GetCultureInfo("en-GB"))} at {from:HH:mm}" : "";
    public string Spoken => $"{Title}, {Counts}, {(open ? "open" : "closed")}";
    // Screen readers take the text of a line from here.
    public override string ToString() => Spoken;

    // Counts what is listed below the heading.
    public void Count(List<SkillRow> all)
    {
        int on = listed.Count(r => r.IsOn), whole = all.Count(r => r.GroupKey == Key);
        Counts = (listed.Count < whole ? $"{listed.Count} of {whole}" : $"{whole}") + (on == listed.Count ? ", all on" : on == 0 ? ", all off" : $", {on} on");
        PropertyChanged?.Invoke(this, new(null));
    }
}

// The line of one skill, agent, plugin or server.
public sealed class SkillRow(Skill skill) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public Skill Skill { get; private set; } = skill;
    public string Name => Skill.Name;
    public string GroupKey { get; } = SkillGroupRow.KeyOf(skill);
    public bool IsOn => Skill.IsOn;
    public bool HasSwitch => Settings.Current.SwitchSkills && Skill.Keys.Count > 0;
    // The four settings Claude Code knows for a skill, with their names here and what they mean.
    public static readonly (SkillState State, string Name, string Meaning)[] Choices =
    [
        (SkillState.On, "On", "Claude and you can use it"), (SkillState.NameOnly, "Name only", "Claude sees no description"),
        (SkillState.TypedOnly, "Typed only", "starts only when you type it"), (SkillState.Off, "Off", "nobody can use it"),
    ];
    // The same for agents, plugins and servers, which are only on or off.
    private static readonly (SkillState State, string Name, string Meaning)[] OfAgents =
        [(SkillState.On, "On", "Claude can start it"), (SkillState.Off, "Off", "Claude can't start it")];
    private static readonly (SkillState State, string Name, string Meaning)[] OfPlugins =
        [(SkillState.On, "On", "everything in it can be used"), (SkillState.Off, "Off", "nothing in it is loaded")];
    private static readonly (SkillState State, string Name, string Meaning)[] OfServers =
        [(SkillState.On, "On", "new sessions connect to it"), (SkillState.Off, "Off", "new sessions don't connect to it")];
    // Those that are possible here.
    public (SkillState State, string Name, string Meaning)[] Options =>
        Skill.Kind switch { ExtensionKind.Agents => OfAgents, ExtensionKind.Plugins => OfPlugins, ExtensionKind.Servers => OfServers, _ => Choices };
    // Agents and servers are switched off by a rule and on by its absence, so a folder can only switch more of them off.
    public bool OnlyBlocked => Skill.Kind is ExtensionKind.Agents or ExtensionKind.Servers;
    public bool HasFour => Skill.Kind == ExtensionKind.Skills;
    // Whether the window has room for them side by side.
    public static bool Wide { get; set; } = true;
    // Whether the settings shown are those of a folder.
    public static bool InFolder { get; set; }
    // What a setting is called in the app.
    public static string NameOf(SkillState state) => Choices.First(c => c.State == state).Name;
    // A path with at most about so many characters. The end says most, so the beginning is left out.
    public static string Short(string path, int most) =>
        path.Length <= Math.Max(most, 12) ? path : "…" + path[^(Math.Max(most, 12) - 1)..];
    public bool IsInherited => InFolder && !Skill.IsOwn;
    // These have no reset: "On" already takes the folder's own rule away.
    public bool CanReset => InFolder && Skill.IsOwn && !OnlyBlocked;
    public Visibility ResetVisibility => !HasParts || !InFolder || OnlyBlocked ? Visibility.Collapsed : Skill.IsOwn ? Visibility.Visible : Visibility.Hidden;
    public string ResetTip => $"Take away this folder's own setting. Then the one for all projects counts again: {NameOf(Skill.Inherited)}.";
    public bool HasParts => HasSwitch && Wide;
    public bool HasList => HasSwitch && !Wide;
    public bool SetOn => Skill.Setting == SkillState.On;
    public bool SetNameOnly => Skill.Setting == SkillState.NameOnly;
    public bool SetTypedOnly => Skill.Setting == SkillState.TypedOnly;
    public bool SetOff => Skill.Setting == SkillState.Off;
    public string SettingWithArrow => $"{NameOf(Skill.Setting)}{(InFolder && Skill.IsOwn ? " (only here)" : "")}  ▾";
    // Beside the choice, the state is only written out if the skill's own header limits it further.
    public string StateBeside => HasSwitch && Skill.State == Skill.Setting && Skill.Why == "" ? "" : State;
    // The dot that shows how long ago a skill or server was used, and the words for it when the mouse is on the dot. Without a record,
    // and for agents and plugins, there is no dot.
    public string LastUse => SkillReader.LastUse(Skill, DateTime.Now);
    public bool HasUse => LastUse != "";
    public System.Windows.Media.Brush? UseDot => SkillReader.DaysUnused(Skill, DateTime.Now) is { } days ? Theme.UseDot(days, SkillReader.LongUnused) : null;
    // What is off is paler.
    public double Strength => IsOn ? 1 : 0.55;
    public string Description => Skill.Description == "" ? "No description" : Skill.Description;
    // Below the name of a server: what is wrong with it, and behind that the description if there is one.
    public string Problem => Skill.Problem == "" ? "" : char.ToUpperInvariant(Skill.Problem[0]) + Skill.Problem[1..];
    public string AfterProblem => Problem == "" ? Description : Skill.Description == "" ? "" : "   " + Description;
    // Behind the name while all projects are shown: a folder that treats it differently.
    public string Elsewhere => Skill.Elsewhere.Count == 0 ? ""
        : $"   {NameOf(Skill.Elsewhere[0].Setting).ToLowerInvariant()} in {Short(Skill.Elsewhere[0].Folder, 40)}" + (Skill.Elsewhere.Count > 1 ? $" and {Skill.Elsewhere.Count - 1} more" : "");
    // How much a plugin adds to every session, as far as Claude Code has said it.
    private string Cost => Skill.Kind == ExtensionKind.Plugins ? ClaudePlugins.Cost(Skill) ?? "" : "";
    // Behind the name: the model of an agent, the version of a plugin and what it adds to a session, or the size of a server.
    public string Remark => string.Concat(new[] { Skill.Remark, Cost == "" ? "" : $"{Cost} tokens" }.Where(t => t != "").Select(t => "   " + t));
    // Behind the name: the source, or else the author, where the group does not already say it, and a skill of the same name elsewhere. For a server
    // it is the website it runs on.
    public string Source
    {
        get
        {
            string source = Skill.Kind != ExtensionKind.Servers && Skill.Group is SkillGroup.Mine or SkillGroup.Unknown or SkillGroup.BuiltIn ? "" : Skill.Source == "" && Skill.Group == SkillGroup.Copied ? Skill.Author : Skill.Source.Split(' ')[0].Replace("https://", "").Replace("www.", "").TrimEnd('/', ',');
            return (source == "" ? "" : $"   {source}") + (Skill.AlsoIn == "" ? "" : $"   {Also}");
        }
    }
    private string Also => Skill.Kind == ExtensionKind.Skills ? $"also in {Skill.AlsoIn}" : $"same name as {Skill.AlsoIn}";
    public string State => Skill.Why != "" ? Skill.Why : Skill.State switch
    {
        SkillState.On => "on",
        SkillState.NameOnly => "on, name only",
        SkillState.TypedOnly => "only when you type it",
        SkillState.ClaudeOnly => "only Claude can start it",
        SkillState.Off => "off",
        SkillState.PluginOff => "plugin is off",
        _ => "only in one project",
    };
    public string Tip => $"{Name}: {State}\n{(Skill.Problem == "" ? "" : $"It {Skill.Problem}.\n")}\n{Description}\n" + (Skill.Source == "" || Skill.Kind == ExtensionKind.Servers ? "" : $"\nSource: {Skill.Source}") + (Skill.Author == "" || Skill.Kind == ExtensionKind.Plugins ? "" : $"\nAuthor: {Skill.Author}") + (Skill.Details == "" ? "" : $"\n{Skill.Details}")
        + (Cost == "" ? "" : $"\nAdds to every session while it is on: {Cost} tokens (Claude Code's estimate)") + (Skill.AlsoIn == "" ? "" : $"\n{char.ToUpperInvariant(Also[0])}{Also[1..]}")
        + (InFolder && Skill.IsOwn ? $"\nOnly in this folder. In all projects: {NameOf(Skill.Inherited)}" : "") + string.Concat(Skill.Elsewhere.Select(o => $"\n{NameOf(o.Setting)} in {o.Folder}")) + (Skill.File == null ? "" : $"\n{Skill.File}");
    public string Spoken => $"{Name}, {State}{(InFolder && Skill.IsOwn ? ", only in this folder" : "")}{(Skill.Problem == "" ? "" : ", " + Skill.Problem)}{(Elsewhere == "" ? "" : ", " + Elsewhere.Trim())}{(HasUse ? ", " + LastUse.ToLowerInvariant().Replace(">", "for more than ") : "")}. {Description}";
    // Screen readers take the text of a line from here.
    public override string ToString() => Spoken;

    // Whether this is the same one, whatever its state.
    public bool IsSame(Skill other) =>
        (other.Kind, other.Group, other.Id, other.Name, other.Description, other.Source, other.File, other.AlsoIn) == (Skill.Kind, Skill.Group, Skill.Id, Skill.Name, Skill.Description, Skill.Source, Skill.File, Skill.AlsoIn);

    // Whether the line contains the text in the search field, in its name or in what is known about it.
    public bool Matches(string sought) => sought == "" || $"{Skill.Name} {Skill.Description} {Skill.Source} {Skill.Market} {Skill.Author} {Skill.Details}".Contains(sought, StringComparison.CurrentCultureIgnoreCase);

    // Takes over the newest state. The line stays where it is and only shows other values.
    public void Update(Skill skill)
    {
        Skill = skill;
        PropertyChanged?.Invoke(this, new(null));
    }
}
