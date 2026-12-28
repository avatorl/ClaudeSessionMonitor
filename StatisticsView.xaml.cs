// Shows the token statistics: reads them while the view is on screen, and draws the numbers, bars and line chart.
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Shapes;
using System.Windows.Threading;
using ClaudeSessionMonitor.Core;

namespace ClaudeSessionMonitor;

public partial class StatisticsView : UserControl
{
    // The most sessions of an opened category shown with a bar of their own; the rest are added up in a line of text.
    private const int MostSessions = 15;
    private const string NoCategory = "Not categorized yet";
    private const string Explanation = "Asks Claude Haiku. Sends session titles and folder names (no file contents) to Anthropic, and counts against your plan.";
    private readonly CategoryStore _categories = new(System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClaudeSessionMonitor", "categories.json"));
    private bool _categorizing, _redoing;
    // Whether the numbers are shown as dollars; tokens when the app starts.
    private bool _cost, _pricing;
    private string _priceProblem = "";
    // What went wrong at the last try, if anything.
    private string _problem = "";
    private const double ChartTop = 8, ChartBottom = 22, ChartLeftEdge = 52, ChartRightEdge = 10;

    private readonly UsageStats _stats = new(ClaudeReader.DefaultFolder);
    private readonly DispatcherTimer _again = new() { Interval = TimeSpan.FromSeconds(30) };
    // What was read, and the same with only the chosen kinds of tokens, which is what is on screen.
    private Statistics? _read, _shown;
    // Which kinds are chosen: input, output, cache write and cache read. When the app starts, all but cache read, which
    // is so much more than the others that they could hardly be seen.
    private readonly bool[] _chosen = [true, true, true, false];
    private bool _reading;
    // The one category that is opened into its sessions, or none.
    private string? _open;
    // The parts of the line chart that follow the mouse.
    private Line? _pointer;
    private Ellipse? _dot;
    private Border? _note;
    private double _top;

    // Names of running sessions, which the app knows better than the logs do.
    public Func<IReadOnlyDictionary<string, string>>? RunningNames { get; set; }

    // Reads when the view appears, and again every half minute while it stays. Nothing is read while it is not shown.
    public StatisticsView()
    {
        InitializeComponent();
        _again.Tick += (_, _) => Update();
        // Allowing or forbidding the categories shows at once.
        Settings.Current.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(Settings.AiAssistance)) return;
            if (!Settings.Current.AiAssistance) _cost = false;
            if (_read != null) Draw(_read);
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                Scroll.ScrollToTop();
                _again.Start();
                Update();
            }
            else _again.Stop();
        };
    }

    // Gets the newest numbers away from the window's thread, because the first time takes a while.
    private async void Update()
    {
        if (_reading) return;
        _reading = true;
        if (_shown == null) Waiting.Text = "Reading Claude Code's logs. The first time can take a while.";
        try
        {
            var today = DateOnly.FromDateTime(DateTime.Now);
            bool firstTime = _shown == null;
            var prices = Settings.Current.Prices;
            var found = await Task.Run(() =>
            {
                var result = _stats.Read(today, prices);
                // Reading all logs for the first time uses a lot of memory for a moment. .NET would hold on to it for a long
                // time, so it is asked to give it back to Windows now.
                if (firstTime) GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive);
                return result;
            });
            Draw(found);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Waiting.Text = $"Claude Code's logs could not be read. Open this view again in a moment. Details: {e.Message}";
            Waiting.Visibility = Visibility.Visible;
        }
        finally { _reading = false; }
    }

    // Fills the view with the numbers.
    private void Draw(Statistics all)
    {
        _read = all;
        var s = _shown = Chosen(_cost && all.Cost != null ? all.Cost : all);
        bool any = all.Total.Total > 0;
        Waiting.Text = "Claude Code's logs hold no token use from the last 30 days.";
        Waiting.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        Page.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        if (!any) return;

        ShowUnits(all);
        var whole = _cost && all.Cost != null ? all.Cost : all;
        var left = new[] { "input", "output", "cache write", "cache read" }.Where((_, i) => !_chosen[i]).ToList();
        Caption.Text = (_cost ? "Estimated cost, last 30 days" : "Tokens in the last 30 days") + (left.Count > 0 ? $", without {string.Join(" and ", left)}" : "");
        Total.Text = Amount(s.Total.Total);
        Total.ToolTip = Exact(s.Total.Total);

        Kinds.Children.Clear();
        var kinds = new (string Name, long Count, string Meaning)[]
        {
            ("Input", whole.Total.Input, "Text sent to Claude that was not stored for reuse"),
            ("Output", whole.Total.Output, "What Claude wrote"),
            ("Cache write", whole.Total.CacheWrite, "Text stored for reuse"),
            ("Cache read", whole.Total.CacheRead, "Stored text used again. It costs much less than the other kinds."),
        };
        for (int i = 0; i < kinds.Length; i++)
        {
            var (name, count, meaning) = kinds[i];
            var words = new StackPanel();
            // The square in front of the name has the kind's colour in the bars.
            var swatch = new Rectangle { Width = 9, Height = 9, Margin = new(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            swatch.SetResourceReference(Shape.FillProperty, $"Kind{i}");
            var caption = new StackPanel { Orientation = Orientation.Horizontal };
            caption.Children.Add(swatch);
            caption.Children.Add(Words(name, "SizeSmall", "Text"));
            words.Children.Add(caption);
            var value = Words(Amount(count), "SizeTitle", "Text");
            value.FontWeight = FontWeights.SemiBold;
            words.Children.Add(value);
            var card = new ToggleButton
            {
                Style = (Style)Resources["Card"], Content = words, IsChecked = _chosen[i],
                ToolTip = $"{meaning}\n{Exact(count)}\nClick to {(_chosen[i] ? "leave it out" : "include it")}",
            };
            System.Windows.Automation.AutomationProperties.SetName(card, $"{name} {Amount(count)}");
            int kind = i;
            card.Click += (_, _) =>
            {
                // At least one kind stays chosen, because nothing would be left to show.
                _chosen[kind] = !_chosen[kind] || _chosen.Count(on => on) == 1;
                if (_read != null) Draw(_read);
            };
            Kinds.Children.Add(card);
        }

        long most = s.Models.Max(m => m.Tokens.Total);
        ModelsHeading.Text = $"{Measured} by model ({s.Models.Count})";
        ModelsNote.Text = BarNote() + " Last 30 days, subagents included.";
        Models.Children.Clear();
        foreach (var m in s.Models) Models.Children.Add(Bar(ModelName(m.Model), m.Model, m.Tokens, most));

        DrawSessions(s);

        DrawChart();
    }

    // The switch between tokens and dollars, and what is to be said about the prices.
    private void ShowUnits(Statistics all)
    {
        Units.Visibility = Settings.Current.AiAssistance ? Visibility.Visible : Visibility.Collapsed;
        (AsTokens.IsChecked, AsCost.IsChecked) = (!_cost, _cost);
        PriceNote.Visibility = Footnote.Visibility = _cost ? Visibility.Visible : Visibility.Collapsed;
        var unpriced = all.Unpriced?.Select(ModelName).ToList() ?? [];
        PriceNote.Text = _pricing ? "Asking Claude Haiku for today's prices…"
            : _priceProblem != "" ? _priceProblem
            : unpriced.Count > 0 ? $"Not included, price unknown: {string.Join(", ", unpriced)}." : "";
        if (PriceNote.Text == "") PriceNote.Visibility = Visibility.Collapsed;
        // Says which day's prices these are: also earlier use is counted with them, though prices can change.
        Footnote.Text = Settings.Current.PricesFetched is { } when
            ? $"Estimate at API list prices of {when:d MMMM yyyy}, also for earlier use; a model's price may have been different then. Subscriptions are not billed this way."
            : "";
    }

    private void TokensClicked(object sender, RoutedEventArgs e)
    {
        _cost = false;
        if (_read != null) Draw(_read);
    }

    // Shows dollars, with the prices read afresh. The ones known from before are shown until the new ones are there.
    private void CostClicked(object sender, RoutedEventArgs e)
    {
        bool switched = !_cost;
        _cost = true;
        if (_read == null) return;
        Draw(_read);
        // A click on the already pressed button asks again only if the last try failed.
        if (switched || _priceProblem != "") FetchPrices();
    }

    // Asks Claude for the prices of the models that were used, and keeps them.
    // WARNING: sends the model names to Anthropic and counts against the user's plan. Claude reads one web page for it.
    // Only a click on "$ Cost" gets here.
    private async void FetchPrices()
    {
        if (_pricing || _read == null || !Settings.Current.AiAssistance) return;
        (_pricing, _priceProblem) = (true, "");
        Draw(_read);
        // Only names that look like Claude's models are sent.
        var models = _read.Models.Select(m => m.Model).Where(m => m.StartsWith("claude-", StringComparison.Ordinal) && m.Length < 60).ToList();
        try
        {
            string reply = await Categorizer.AskAsync(string.Join("\n", models), Pricing.Task, Pricing.Site);
            var found = Pricing.Answer(reply, models);
            if (found.Count == 0) throw new InvalidOperationException("Claude's answer held no prices. Try again later.");
            // Prices known from before stay for models that are no longer in the list.
            var all = new Dictionary<string, ModelPrice>(Settings.Current.Prices ?? []);
            foreach (var (model, price) in found) all[model] = price;
            (Settings.Current.Prices, Settings.Current.PricesFetched) = (all, DateTime.Now);
        }
        catch (Exception problem) when (problem is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _priceProblem = $"The prices could not be read. {problem.Message}";
        }
        finally { _pricing = false; }
        Draw(_read);
        // Adds everything up again with the new prices.
        Update();
    }

    // What is measured, for the titles, and which kinds are in it, such as "input, output and cache write".
    private string Measured => _cost ? "Estimated cost" : "Tokens";

    private string ChosenNames()
    {
        var kinds = new[] { "input", "output", "cache write", "cache read" }.Where((_, i) => _chosen[i]).ToList();
        return kinds.Count == 1 ? kinds[0] : $"{string.Join(", ", kinds.SkipLast(1))} and {kinds[^1]}";
    }

    // The subtitle of a bar chart: what a bar and the number beside it stand for.
    private string BarNote() => _chosen.Count(on => on) == 1
        ? $"Each bar and its number: {ChosenNames()}."
        : $"Each bar is {ChosenNames()}, in the colours of the cards. The number is their sum.";

    // Only the chosen kinds of tokens.
    private Tokens Chosen(Tokens t) =>
        new(_chosen[0] ? t.Input : 0, _chosen[1] ? t.Output : 0, _chosen[2] ? t.CacheWrite : 0, _chosen[3] ? t.CacheRead : 0);

    // The same statistics with only the chosen kinds, the biggest models and sessions first again.
    private Statistics Chosen(Statistics s) => new(Chosen(s.Total),
        s.Models.Select(m => m with { Tokens = Chosen(m.Tokens) }).OrderByDescending(m => m.Tokens.Total).ToList(),
        s.Sessions.Select(x => x with { Tokens = Chosen(x.Tokens) }).OrderByDescending(x => x.Tokens.Total).ToList(),
        s.Days.Select(d => d with { Tokens = Chosen(d.Tokens) }).ToList());

    // The name shown for a session: that of the running one, else its title, else its folder.
    private static string NameOf(SessionUse x, IReadOnlyDictionary<string, string>? running)
    {
        if (running != null && running.TryGetValue(x.Id, out var name) && name != "") return name;
        string folder = System.IO.Path.GetFileName(x.Folder.TrimEnd('\\', '/'));
        return x.Title != "" ? x.Title : folder != "" ? folder : "Untitled session";
    }

    // The sessions, grouped by the categories Claude gave them. A click on a category opens it into its sessions. While
    // the user has not allowed that, or none has a category yet, the biggest sessions are listed by themselves.
    private void DrawSessions(Statistics s)
    {
        var names = RunningNames?.Invoke();
        bool allowed = Settings.Current.AiAssistance;
        var groups = s.Sessions.GroupBy(x => (allowed ? _categories.Of(x.Id) : null) ?? NoCategory)
            .Select(g => (Name: g.Key, Sessions: g.ToList(), Tokens: g.Aggregate(new Tokens(), (sum, one) => sum + one.Tokens)))
            // What has no category yet stands last.
            .OrderBy(g => g.Name == NoCategory).ThenByDescending(g => g.Tokens.Total).ToList();
        int missing = s.Sessions.Count(x => _categories.Of(x.Id) == null);
        int categories = groups.Count(g => g.Name != NoCategory);
        SessionsHeading.Text = categories == 0 ? $"{Measured} by session ({s.Sessions.Count})"
            : $"{Measured} by category ({categories}) and session ({s.Sessions.Count})";
        SessionsNote.Text = BarNote() + (categories == 0 ? $" The {MostSessions} biggest sessions are listed." : " Click a category to see its sessions.")
            + " A session includes its subagents.";

        CategorizePanel.Visibility = allowed ? Visibility.Visible : Visibility.Collapsed;
        CategorizeButton.Visibility = missing > 0 && !_redoing ? Visibility.Visible : Visibility.Collapsed;
        CategorizeButton.Content = _categorizing ? "Asking Claude Haiku…" : $"Categorize {missing} {(missing == 1 ? "session" : "sessions")}";
        RecategorizeButton.Visibility = categories > 0 || _redoing ? Visibility.Visible : Visibility.Collapsed;
        RecategorizeButton.Content = _redoing ? "Asking Claude Haiku…" : "Recategorize all";
        CategorizeButton.IsEnabled = RecategorizeButton.IsEnabled = !_categorizing;
        CategorizeNote.Text = _problem != "" ? _problem : missing > 0 ? Explanation : "";

        Sessions.Children.Clear();
        if (categories == 0)
        {
            AddSessions(s.Sessions, s.Sessions.Max(x => x.Tokens.Total), names, 0);
            return;
        }
        long most = groups.Max(g => g.Tokens.Total);
        foreach (var group in groups)
        {
            bool open = group.Name == _open;
            var line = Bar($"{(open ? "▾" : "▸")}  {group.Name} ({group.Sessions.Count})",
                $"{group.Name}\nClick to {(open ? "close" : "see the sessions")}", group.Tokens, most);
            line.Cursor = Cursors.Hand;
            line.MouseLeftButtonUp += (_, _) =>
            {
                _open = open ? null : group.Name;
                DrawSessions(s);
            };
            Sessions.Children.Add(line);
            // The sessions of the opened category stand further in, with bars on the same scale as the categories.
            if (open) AddSessions(group.Sessions, most, names, 20);
        }
    }

    // Lines for the biggest of some sessions, and one line of text for the rest.
    private void AddSessions(IReadOnlyList<SessionUse> sessions, long most, IReadOnlyDictionary<string, string>? names, double indent)
    {
        foreach (var x in sessions.Take(MostSessions))
        {
            string name = NameOf(x, names);
            Sessions.Children.Add(Bar(name, $"{name}\n{x.Folder}", x.Tokens, most, indent));
        }
        var rest = sessions.Skip(MostSessions).Aggregate(new Tokens(), (sum, one) => sum + one.Tokens);
        if (rest.Total == 0) return;
        var others = Words($"{sessions.Count - MostSessions} other sessions together: {Amount(rest.Total)}", "SizeSmall", "Muted");
        others.Margin = new(indent, 4, 0, 4);
        others.ToolTip = Parts(rest);
        Sessions.Children.Add(others);
    }

    private void CategorizeClicked(object sender, RoutedEventArgs e) => Categorize(all: false);
    private void RecategorizeClicked(object sender, RoutedEventArgs e) => Categorize(all: true);

    // Asks Claude about the sessions without a category, or about all of them, a batch at a time.
    // WARNING: sends titles and folder names to Anthropic; see Categorizer.AskAsync. Only the two buttons start it. With
    // "all", the earlier categories are replaced, but only once every batch was answered, so a failure loses nothing.
    private async void Categorize(bool all)
    {
        if (_categorizing || _shown is not { } s) return;
        (_categorizing, _redoing, _problem) = (true, all, "");
        DrawSessions(s);
        var names = RunningNames?.Invoke();
        // Of the folder, only the name is sent, not where it is.
        var waiting = s.Sessions.Where(x => all || _categories.Of(x.Id) == null)
            .Select(x => new ToCategorize(x.Id, NameOf(x, names), System.IO.Path.GetFileName(UsageStats.ProjectOf(x.Folder).TrimEnd('\\')),
                string.Join(", ", x.WorkedIn)))
            .ToList();
        var redone = new Dictionary<string, string>();
        try
        {
            foreach (var batch in waiting.Chunk(Categorizer.MostAtOnce))
            {
                // Unticking the setting meanwhile stops before the next call.
                if (!Settings.Current.AiAssistance) return;
                var existing = all ? redone.Values.Distinct().Order().ToList() : _categories.Names;
                string reply = await Categorizer.AskAsync(Categorizer.Question(batch, existing));
                var found = Categorizer.Answer(reply, batch);
                if (found.Count == 0) throw new InvalidOperationException("Claude's answer could not be understood. Try again.");
                if (all)
                    foreach (var (id, category) in found) redone[id] = category;
                else
                {
                    _categories.Add(found);
                    if (_shown is { } now) DrawSessions(now);
                }
            }
            if (all && redone.Count > 0) _categories.Replace(redone);
        }
        catch (Exception problem) when (problem is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _problem = $"The sessions could not be categorized. {problem.Message}";
        }
        finally
        {
            _categorizing = _redoing = false;
            if (_shown is { } latest) DrawSessions(latest);
        }
    }

    // One line of a bar chart: the name, a bar as long as its share of the biggest with a piece for each kind of tokens, and
    // the number.
    private FrameworkElement Bar(string name, string about, Tokens tokens, long most, double indent = 0)
    {
        var line = new Grid { Margin = new(0, 3, 0, 3), Background = System.Windows.Media.Brushes.Transparent };
        line.ColumnDefinitions.Add(new() { Width = new(2, GridUnitType.Star), MaxWidth = 280 });
        line.ColumnDefinitions.Add(new() { Width = new(3, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new() { Width = new(5.5 * Settings.Current.FontSize) });
        line.ToolTip = $"{about}\n{Parts(tokens)}";

        var label = Words(name, "SizeSmall", "Text");
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.Margin = new(indent, 0, 10, 0);
        line.Children.Add(label);

        // A column for each kind, as wide as its share, and one for the empty room behind the bar. A kind that is there
        // at all keeps a sliver that can be seen.
        var room = new Grid { VerticalAlignment = VerticalAlignment.Center };
        long[] counts = [tokens.Input, tokens.Output, tokens.CacheWrite, tokens.CacheRead];
        for (int i = 0; i < counts.Length; i++)
        {
            room.ColumnDefinitions.Add(new() { Width = new(most > 0 ? (double)counts[i] / most : 0, GridUnitType.Star), MinWidth = counts[i] > 0 ? 2 : 0 });
            var piece = new Border { Height = 8 };
            piece.SetResourceReference(Border.BackgroundProperty, $"Kind{i}");
            Grid.SetColumn(piece, i);
            room.Children.Add(piece);
        }
        room.ColumnDefinitions.Add(new() { Width = new(most > 0 ? 1 - (double)tokens.Total / most : 1, GridUnitType.Star) });
        Grid.SetColumn(room, 1);
        line.Children.Add(room);

        var number = Words(Amount(tokens.Total), "SizeSmall", "Muted");
        number.TextAlignment = TextAlignment.Right;
        Grid.SetColumn(number, 2);
        line.Children.Add(number);
        return line;
    }

    private void ChartResized(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) DrawChart();
    }

    // Where a day and a number of tokens are in the chart.
    private double X(int day) => ChartLeftEdge + day * (Chart.ActualWidth - ChartLeftEdge - ChartRightEdge) / (UsageStats.DaysShown - 1);
    private double Y(long tokens) => ChartTop + (1 - tokens / _top) * (Chart.Height - ChartTop - ChartBottom);

    // Draws the grid, the line through the 30 days and the dates below.
    private void DrawChart()
    {
        Chart.Children.Clear();
        (_pointer, _dot, _note) = (null, null, null);
        if (_shown is not { } s) return;

        // The heading says what the line adds up. With one kind chosen it has that kind's colour, as in the bars; with
        // several it has the colour of the text, because it is their sum.
        bool one = _chosen.Count(on => on) == 1;
        string ink = one ? $"Kind{Array.IndexOf(_chosen, true)}" : "Text";
        ChartHeading.Text = $"{Measured} by day";
        ChartNote.Text = (one ? $"The line shows {ChosenNames()}" : $"The line is the sum of {ChosenNames()}")
            + " for each of the last 30 days. Point at it for one day's numbers.";
        if (Chart.ActualWidth <= ChartLeftEdge + ChartRightEdge) return;

        // The top of the chart is the next round number above the busiest day, so that the grid lines read easily.
        long peak = Math.Max(1, s.Days.Max(d => d.Tokens.Total));
        double unit = Math.Pow(10, Math.Floor(Math.Log10(peak)));
        _top = unit * new[] { 1.0, 2, 4, 6, 8, 10 }.First(step => step * unit >= peak);

        foreach (double part in new[] { 0, 0.5, 1 })
        {
            double y = Y((long)(_top * part));
            Add(new Line { X1 = ChartLeftEdge, X2 = Chart.ActualWidth - ChartRightEdge, Y1 = y, Y2 = y, StrokeThickness = 1 }, Shape.StrokeProperty, "Line");
            var value = Words(Amount((long)(_top * part)), "SizeSmall", "Muted");
            value.Width = ChartLeftEdge - 8;
            value.TextAlignment = TextAlignment.Right;
            Place(value, 0, y - 9);
        }

        // A date every week, counted back from today.
        for (int day = UsageStats.DaysShown - 1; day >= 0; day -= 7)
        {
            var date = Words(s.Days[day].Day.ToString("d MMM"), "SizeSmall", "Muted");
            date.Width = 60;
            date.TextAlignment = TextAlignment.Center;
            Place(date, Math.Min(X(day) - 30, Chart.ActualWidth - 60), Chart.Height - ChartBottom + 4);
        }

        var line = new Polyline { StrokeThickness = 2, StrokeLineJoin = System.Windows.Media.PenLineJoin.Round };
        for (int day = 0; day < s.Days.Count; day++) line.Points.Add(new(X(day), Y(s.Days[day].Tokens.Total)));
        Add(line, Shape.StrokeProperty, ink);

        _pointer = new Line { Y1 = ChartTop, Y2 = Chart.Height - ChartBottom, StrokeThickness = 1, Visibility = Visibility.Hidden };
        Add(_pointer, Shape.StrokeProperty, "Muted");
        _dot = new Ellipse { Width = 9, Height = 9, Visibility = Visibility.Hidden };
        Add(_dot, Shape.FillProperty, ink);
        _note = new Border { CornerRadius = new(4), Padding = new(8, 5, 8, 5), Visibility = Visibility.Hidden, IsHitTestVisible = false, BorderThickness = new(1) };
        _note.SetResourceReference(Border.BackgroundProperty, "Menu");
        _note.SetResourceReference(Border.BorderBrushProperty, "Line");
        _note.Child = Words("", "SizeSmall", "Text");
        Chart.Children.Add(_note);

        void Add(Shape shape, DependencyProperty colour, string name)
        {
            shape.SetResourceReference(colour, name);
            Chart.Children.Add(shape);
        }
        void Place(UIElement element, double left, double top)
        {
            Canvas.SetLeft(element, left);
            Canvas.SetTop(element, top);
            Chart.Children.Add(element);
        }
    }

    // Marks the day nearest to the mouse and says what was used on it.
    private void ChartPointed(object sender, MouseEventArgs e)
    {
        if (_shown is not { } s || _pointer == null || _dot == null || _note == null) return;
        double step = (Chart.ActualWidth - ChartLeftEdge - ChartRightEdge) / (UsageStats.DaysShown - 1);
        int day = Math.Clamp((int)Math.Round((e.GetPosition(Chart).X - ChartLeftEdge) / step), 0, s.Days.Count - 1);
        var use = s.Days[day];

        double x = X(day), y = Y(use.Tokens.Total);
        _pointer.X1 = _pointer.X2 = x;
        Canvas.SetLeft(_dot, x - 4.5);
        Canvas.SetTop(_dot, y - 4.5);
        ((TextBlock)_note.Child).Text = $"{use.Day:dddd, d MMMM}\n{Parts(use.Tokens)}";
        _note.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        // Beside the pointer, on the side that has room.
        double width = _note.DesiredSize.Width;
        Canvas.SetLeft(_note, x + 10 + width <= Chart.ActualWidth ? x + 10 : Math.Max(0, x - 10 - width));
        Canvas.SetTop(_note, ChartTop);
        _pointer.Visibility = _dot.Visibility = _note.Visibility = Visibility.Visible;
    }

    private void ChartLeft(object sender, MouseEventArgs e)
    {
        if (_pointer != null && _dot != null && _note != null) _pointer.Visibility = _dot.Visibility = _note.Visibility = Visibility.Hidden;
    }

    // A text in one of the app's sizes and colours, which follow the settings.
    private static TextBlock Words(string text, string size, string colour)
    {
        var block = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
        block.SetResourceReference(TextBlock.FontSizeProperty, size);
        block.SetResourceReference(TextBlock.ForegroundProperty, colour);
        return block;
    }

    // The total and the chosen kinds in it, for a tooltip.
    private string Parts(Tokens t)
    {
        var parts = new[] { ("Input", t.Input), ("Output", t.Output), ("Cache write", t.CacheWrite), ("Cache read", t.CacheRead) }
            .Where((_, i) => _chosen[i]).Select(p => $"{p.Item1} {Amount(p.Item2)}");
        return $"{Amount(t.Total)}{(_cost ? "" : " tokens")}\n{string.Join("\n", parts)}";
    }

    // An amount as shown: tokens, or in the cost view dollars.
    private string Amount(long n) => _cost ? Money(n) : Short(n);

    // Millionths of a dollar as money.
    private static string Money(long millionths) => millionths switch
    {
        0 => "$0",
        < 10_000 => "<$0.01",
        < 100_000_000 => $"${millionths / 1e6:0.00}",
        _ => $"${millionths / 1e6:N0}",
    };

    // An amount in full, for a tooltip.
    private string Exact(long n) => _cost ? $"${n / 1e6:N2}" : $"{n:N0} tokens";

    // A large number in a few characters, such as 1.2 M.
    private static string Short(long n) => n switch
    {
        >= 999_500_000 => $"{n / 1e9:0.##} B",
        >= 999_500 => $"{n / 1e6:0.#} M",
        >= 1000 => $"{n / 1e3:0.#} K",
        _ => n.ToString(),
    };

    // Turns "claude-opus-5-6" into "Opus 5.6". A name of another form is shown as it is.
    private static string ModelName(string model)
    {
        var parts = model.Split('-').ToList();
        if (parts.Count < 3 || parts[0] != "claude") return model == "" ? "Unknown model" : model;
        // A date at the end says which release it is, which is left out.
        var numbers = parts.Skip(2).TakeWhile(p => p.Length < 3 && p.All(char.IsAsciiDigit)).ToList();
        if (numbers.Count == 0 || parts[1].Length == 0) return model;
        return $"{char.ToUpperInvariant(parts[1][0])}{parts[1][1..]} {string.Join('.', numbers)}";
    }
}
