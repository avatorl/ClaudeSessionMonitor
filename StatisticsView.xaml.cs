// Shows the token statistics: reads them while the view is on screen, and draws the numbers, prices, bars, line charts and timeline.
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Shapes;
using System.Windows.Threading;
using VitalSignsStrip.Core;

namespace VitalSignsStrip;

public partial class StatisticsView : UserControl
{
    // The most sessions of an opened category shown with a bar of their own; the rest are added up in a line of text.
    private const int MostSessions = 15;
    // The timeline shows as many of the biggest categories or sessions as make up this share of the total, but at most so many.
    private const double TimelineShare = 0.8;
    private const int MostRows = 30;
    private const string NoCategory = "Not categorized yet";
    private const string Explanation = "Asks Claude Haiku. Sends session titles and folder names (no file contents) to Anthropic, and counts against your plan.";
    private readonly CategoryStore _categories = new(System.IO.Path.Combine(Product.Folder, "categories.json"));
    private bool _categorizing, _redoing;
    // Whether the numbers are shown as dollars; tokens when the app starts.
    private bool _cost, _pricing;
    private string _priceProblem = "";
    // The models already asked about, so that one the pricing page doesn't have is not asked about at every click.
    private readonly HashSet<string> _asked = [];
    // What went wrong at the last try, if anything.
    private string _problem = "";

    private readonly UsageStats _stats = new(ClaudeReader.DefaultFolder, UsageFolder());
    // The periods to choose from, in days, and the one chosen; 30 days when the app starts.
    private static readonly int[] Periods = [7, 14, 30, 90];
    private int _days = 30;
    // What was read for each period, so that switching is immediate.
    private Dictionary<int, Statistics> _all = [];
    // The day on which the usage was last saved, and when the next try is due after a problem.
    private DateOnly _collectedOn;
    private Moment _nextTry = Moment.Now + TimeSpan.FromMinutes(3);
    private string _saveProblem = "";
    private readonly DispatcherTimer _again = new() { Interval = TimeSpan.FromSeconds(30) };
    // What was read, and the same with only the chosen kinds of tokens, which is what is on screen.
    private Statistics? _read, _shown;
    // In the cost view, what the shown amounts leave out because its price is not known: the chosen kinds, in tokens.
    private Statistics? _missing;
    // Which kinds are chosen: input, output, cache write and cache read. When the app starts, all but cache read, which
    // is so much more than the others that they could hardly be seen.
    private readonly bool[] _chosen = [true, true, true, false];
    private bool _reading;
    // The one category that is opened into its sessions, or none.
    private string? _open;
    // Whether the sessions are in one list although there are categories. Grouped when the app starts.
    private bool _flat;
    // The same for the timeline, which has buttons of its own.
    private bool _flatTimeline;
    // Whether the cards stand beside the total, or below it because the window is narrow.
    private bool _wide = true;
    // The width that the total and the cards need beside each other.
    private double _needed;
    private readonly LineChart _byDay, _byModel;
    private readonly TimelineChart _timeline;
    private string TokensCaption => $"Tokens in the last {_days} days";
    private string CostCaption => $"Estimated cost, last {_days} days";
    private static readonly string[] KindNames = ["input", "output", "cache write", "cache read"];

    // Names of running sessions, which the app knows better than the logs do.
    public Func<IReadOnlyDictionary<string, string>>? RunningNames { get; set; }

    // Reads when the view appears, and again every half minute while it stays. Nothing is read while it is not shown.
    public StatisticsView()
    {
        InitializeComponent();
        (_byDay, _byModel) = (new(Chart), new(ModelDays));
        LineChart.LineUp(_byDay, _byModel);
        _timeline = new(Timeline, _byModel);
        foreach (int days in Periods)
        {
            var button = new ToggleButton { Style = (Style)Resources["Card"], Content = $"{days} days", Tag = days };
            button.Click += PeriodClicked;
            PeriodButtons.Children.Add(button);
        }
        // The top part changes its layout when the window becomes too narrow for it, and then follows the width.
        Page.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged && _read != null && (!_wide || e.NewSize.Width < _needed)) DrawTop(_read);
        };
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
                // Not if only the settings were open in between.
                if (!IsCovered) Scroll.ScrollToTop();
                _again.Start();
                Update();
            }
            else _again.Stop();
        };
    }

    // Whether the view disappears or comes back only because of the settings page. Set by the window.
    public bool IsCovered { get; set; }

    // Where the usage is kept. Another Claude folder than the normal one gets a folder of its own, so that made-up sessions
    // of a test never mix with the real ones.
    private static string UsageFolder()
    {
        string usage = System.IO.Path.Combine(Product.Folder, "usage");
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR"))) return usage;
        var name = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(ClaudeReader.DefaultFolder.ToLowerInvariant()));
        return System.IO.Path.Combine(usage, "other-" + Convert.ToHexString(name, 0, 4).ToLowerInvariant());
    }

    // Saves the usage once a day, also if this view is never opened. The app calls this all the time; nearly always there is
    // nothing to do. It starts some minutes after the app, when Windows is no longer busy with signing in.
    public async void CollectDaily()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        if (_reading || _collectedOn == today || Moment.Now < _nextTry) return;
        _reading = true;
        try
        {
            string? problem = await Task.Run(() => _stats.Collect(today));
            Collected(today, problem);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Collected(today, e.Message); }
        finally { _reading = false; }
        // While the view is open, its own look follows soon and needs what was read.
        if (IsVisible) Update();
        else await Task.Run(() =>
        {
            _stats.Forget();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive);
        });
    }

    // How often the tools of each MCP server were called in the last 30 days, for the Extensions view. Reads the newest logs first,
    // which can take some seconds. Nothing if they can't be read.
    public async Task<ServerCalls?> CallsAsync()
    {
        // Only one may read at a time.
        while (_reading) await Task.Delay(100);
        _reading = true;
        try
        {
            var today = DateOnly.FromDateTime(DateTime.Now);
            var (calls, problem) = await Task.Run(() =>
            {
                string? problem = _stats.Collect(today);
                var calls = _stats.CallsOf(today, SkillReader.LongUnused);
                // As after the daily look: unless this view was open and keeps its numbers, the memory is given back.
                if (_shown == null)
                {
                    _stats.Forget();
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive);
                }
                return (calls, problem);
            });
            Collected(today, problem);
            return calls;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        finally { _reading = false; }
    }

    // Notes whether saving worked. After a problem it is tried again an hour later, or when the view is opened.
    private void Collected(DateOnly today, string? problem)
    {
        if (problem == null) _collectedOn = today;
        else _nextTry = Moment.Now + TimeSpan.FromHours(1);
        _saveProblem = problem == null ? "" : $"The usage could not be saved, so it may be lost when Claude Code deletes its logs. Check that you can write to {UsageFolder()}. Details: {problem}";
    }

    // Gets the newest numbers away from the window's thread, because the first time takes a while.
    private async void Update()
    {
        _categories.TryAgain();
        if (_reading) return;
        _reading = true;
        if (_shown == null) Waiting.Text = "Reading Claude Code's logs. The first time can take a while.";
        try
        {
            var today = DateOnly.FromDateTime(DateTime.Now);
            bool firstTime = _shown == null;
            var prices = Settings.Current.Prices;
            var (found, problem) = await Task.Run(() =>
            {
                string? problem = _stats.Collect(today);
                var result = Periods.ToDictionary(days => days, days => _stats.Summarize(today, days, prices));
                // Reading all logs for the first time uses a lot of memory for a moment. .NET would hold on to it for a long
                // time, so it is asked to give it back to Windows now.
                if (firstTime) GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive);
                return (result, problem);
            });
            Collected(today, problem);
            _all = found;
            Draw(_all[_days]);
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
        _missing = _cost && all.Missing != null ? Chosen(all.Missing) : null;
        // A short period without use is shown as such, as long as there is use in the longest.
        bool any = _all.Values.Any(a => a.Total.Total > 0);
        Waiting.Text = $"There is no token use from the last {Periods[^1]} days.";
        Waiting.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        Page.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        if (!any) return;

        ShowUnits(all);
        DrawTop(all);

        long most = s.Models.Select(m => m.Tokens.Total).DefaultIfEmpty().Max();
        ModelsHeading.Text = $"{Measured} by model ({s.Models.Count})";
        BarNote(ModelsNote, $" Last {_days} days, subagents included.");
        Models.Children.Clear();
        // When a model was used is told by its tokens, also in the dollar view, where one without a price has no amounts.
        var remarks = all.Models.ToDictionary(m => m.Model, ModelVersions.Remark);
        foreach (var m in s.Models) Models.Children.Add(Bar(ModelName(m.Model), m.Model, m.Tokens, most, MissingOf(m.Model), remark: remarks[m.Model]));

        DrawSessions(s);

        DrawDays(s);
        DrawModelDays(all, s);
        // After the line charts, which decide where the days stand.
        DrawTimeline(s);
    }

    // The total and the cards of the four kinds and, in the dollar view, each model's prices below the cards.
    private void DrawTop(Statistics all) => KeepFocus(Top, () => FillTop(all));

    // The work of DrawTop.
    private void FillTop(Statistics all)
    {
        if (_shown is not { } s) return;
        var whole = _cost && all.Cost != null ? all.Cost : all;
        // Which kinds are in it stands on a line of its own, which stays there while empty. The width is that of the longest
        // text there can be, so that the cards beside it stay in place whatever is clicked.
        int on = _chosen.Count(chosen => chosen);
        string kinds = on == 4 ? "" : on == 3 ? $"without {KindNames[Array.IndexOf(_chosen, false)]}" : $"only {ChosenNames()}";
        var total = new StackPanel { Margin = new(0, 0, 44, 0) };
        total.MinWidth = new[] { TokensCaption, CostCaption, $"only {KindNames[2]} and {KindNames[3]}" }.Max(text =>
        {
            var longest = Words(text, "SizeSmall", "Muted");
            longest.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            return longest.DesiredSize.Width;
        });
        total.Children.Add(Words(_cost ? CostCaption : TokensCaption, "SizeSmall", "Muted"));
        total.Children.Add(new TextBlock { Text = Amount(s.Total.Total, _missing?.Total.Total ?? 0), ToolTip = Exact(s.Total.Total, _missing?.Total.Total ?? 0), FontSize = 30, FontWeight = FontWeights.SemiBold });
        total.Children.Add(Words(kinds, "SizeSmall", "Muted"));
        var cards = Cards(whole.Total, _cost && all.Missing != null ? all.Missing.Total : default);

        // Beside each other if there is room. Before the view has a width, that is assumed.
        var endless = new Size(double.PositiveInfinity, double.PositiveInfinity);
        total.Measure(endless);
        foreach (var card in cards) card.Measure(endless);
        _needed = total.DesiredSize.Width + cards.Sum(c => c.DesiredSize.Width);
        _wide = Page.ActualWidth == 0 || Page.ActualWidth >= _needed;

        Top.Children.Clear();
        Top.RowDefinitions.Clear();
        Top.ColumnDefinitions.Clear();
        for (int i = 0; i < 5; i++) Top.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        if (_wide)
        {
            Put(total, 0, 0);
            for (int i = 0; i < cards.Count; i++)
            {
                cards[i].VerticalAlignment = VerticalAlignment.Bottom;
                Put(cards[i], 0, i + 1);
            }
        }
        else
        {
            var row = new WrapPanel { Margin = new(0, 6, 0, 0), MaxWidth = Page.ActualWidth };
            foreach (var card in cards)
            {
                card.Margin = new(0, 0, 8, 6);
                row.Children.Add(card);
            }
            Put(total, 0, 0, 5);
            Put(row, 1, 0, 5);
        }

        PriceUnits.Visibility = _cost ? Visibility.Visible : Visibility.Collapsed;
        if (!_cost) return;
        PriceUnits.Text = "Cache write has two prices: for text kept 5 minutes and for text kept 1 hour.";
        var priced = whole.Models.Select(m => (m.Model, Price: Settings.Current.Prices?.GetValueOrDefault(m.Model))).ToList();
        // All prices get as many decimals as the one that needs most, and at least two, so that they line up.
        var every = priced.Where(p => p.Price != null).SelectMany(p => p.Price!.Above is { } above ? Five(p.Price).Concat(Five(above)) : Five(p.Price)).ToList();
        string form = Enumerable.Range(2, 4).Where(n => every.All(p => Math.Abs(p - Math.Round(p, n)) < 1e-9)).Select(n => "0." + new string('0', n)).FirstOrDefault("0.00000");

        var title = Words("Prices in dollars per million tokens" + (Settings.Current.PricesFetched is { } day ? $", as of {Date(day)}" : ""), "SizeSmall", "Text");
        title.FontWeight = FontWeights.SemiBold;
        title.Margin = new(0, 18, 0, 6);
        title.TextWrapping = TextWrapping.Wrap;
        Put(title, Top.RowDefinitions.Count, 0, 5);
        PutPrices("Model", ["Input", "Output", "Write\n5 min", "Write\n1 hour", "Cache read"], "Muted");
        var under = new Border { Height = 1, Margin = new(0, 2, 8, 3) };
        under.SetResourceReference(Border.BackgroundProperty, "Line");
        Put(under, Top.RowDefinitions.Count, 0, 5);
        foreach (var (model, price) in priced)
        {
            PutPrices(ModelName(model), price == null ? ["?", "?", "?", "?", "?"] : Prices(price), "Text");
            // Some models cost more for long texts.
            if (price?.Above is { } above) PutPrices($"  if sent over {Short(price.Over)}", Prices(above), "Muted");
        }

        // The five prices of a model, in the order of the columns.
        static double[] Five(ModelPrice p) => [p.Input, p.Output, p.Write5m, p.Write1h, p.Read];
        string[] Prices(ModelPrice p) => Five(p).Select(dollars => dollars.ToString(form)).ToArray();
        // One line of the table: a name and five texts, the third and fourth side by side below the card of the cache
        // writes. In a wide window they end where the cards end.
        void PutPrices(string name, string[] texts, string colour)
        {
            int row = Top.RowDefinitions.Count;
            var label = Words(name, "SizeSmall", colour);
            label.VerticalAlignment = VerticalAlignment.Bottom;
            label.Margin = new(0, 3, 8, 3);
            Put(label, row, 0);
            var cells = texts.Select((text, i) =>
            {
                var cell = Words(text, "SizeSmall", colour);
                (cell.TextAlignment, cell.VerticalAlignment) = (TextAlignment.Right, VerticalAlignment.Bottom);
                // The first of the two write prices needs less room behind it.
                cell.Margin = new(6, 3, i == 2 ? 10 : _wide ? 20 : 8, 3);
                return cell;
            }).ToList();
            var writes = new UniformGrid { Rows = 1, Columns = 2 };
            writes.Children.Add(cells[2]);
            writes.Children.Add(cells[3]);
            Put(cells[0], row, 1);
            Put(cells[1], row, 2);
            Put(writes, row, 3);
            Put(cells[4], row, 4);
        }
        void Put(FrameworkElement element, int row, int column, int across = 1)
        {
            while (Top.RowDefinitions.Count <= row) Top.RowDefinitions.Add(new() { Height = GridLength.Auto });
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            Grid.SetColumnSpan(element, across);
            Top.Children.Add(element);
        }
    }

    // A card for each kind of tokens, with its amount. A click leaves the kind out or takes it in again.
    private List<ToggleButton> Cards(Tokens whole, Tokens missing)
    {
        var cards = new List<ToggleButton>();
        var kinds = new (string Name, long Count, string Meaning)[]
        {
            ("Input", whole.Input, "Text sent to Claude that was not stored for reuse"),
            ("Output", whole.Output, "What Claude wrote"),
            ("Cache write", whole.CacheWrite, "Text stored for reuse"),
            ("Cache read", whole.CacheRead, "Stored text used again. It costs much less than the other kinds."),
        };
        long[] unknown = [missing.Input, missing.Output, missing.CacheWrite, missing.CacheRead];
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
            var value = Words(Amount(count, unknown[i]), "SizeTitle", "Text");
            value.FontWeight = FontWeights.SemiBold;
            words.Children.Add(value);
            var card = new ToggleButton
            {
                Style = (Style)Resources["Card"], Content = words, IsChecked = _chosen[i], Tag = name,
                ToolTip = $"{meaning}\n{Exact(count, unknown[i])}\nClick to {(_chosen[i] ? "leave it out" : "include it")}",
            };
            System.Windows.Automation.AutomationProperties.SetName(card, $"{name} {Amount(count, unknown[i])}");
            int kind = i;
            card.Click += (_, _) =>
            {
                // At least one kind stays chosen, because nothing would be left to show.
                _chosen[kind] = !_chosen[kind] || _chosen.Count(on => on) == 1;
                if (_read != null) Draw(_read);
            };
            cards.Add(card);
        }
        return cards;
    }

    // The switch between tokens and dollars, and what is to be said about the prices.
    private void ShowUnits(Statistics all)
    {
        foreach (var button in PeriodButtons.Children.OfType<ToggleButton>()) button.IsChecked = (int)button.Tag == _days;
        // Says so if the numbers don't go back as far as the period.
        string since = _stats.FirstDay is { } began && began > all.Days[0].Day ? $"The numbers start on {Date(began.ToDateTime(TimeOnly.MinValue))}." : "";
        PeriodNote.Text = string.Join("\n", new[] { since, _saveProblem }.Where(part => part != ""));
        PeriodNote.Visibility = PeriodNote.Text == "" ? Visibility.Collapsed : Visibility.Visible;
        Units.Visibility = Settings.Current.AiAssistance ? Visibility.Visible : Visibility.Collapsed;
        (AsTokens.IsChecked, AsCost.IsChecked) = (!_cost, _cost);
        PriceNote.Visibility = _cost ? Visibility.Visible : Visibility.Collapsed;
        var unpriced = all.Unpriced?.Select(ModelName).ToList() ?? [];
        // Which prices these are comes first, because earlier use is counted with them too, though prices can change.
        string basis = Settings.Current.PricesFetched is { } when
            ? $"All use is priced at the API list prices of {Date(when)}, also if a model's price was different when the session ran. A subscription is not billed this way." : "";
        string news = _pricing ? "Asking Claude Haiku for today's prices…"
            : _priceProblem != "" ? _priceProblem
            : unpriced.Count > 0 ? $"Not included, price unknown: {string.Join(", ", unpriced)}." : "";
        PriceNote.Text = string.Join("\n", new[] { basis, news }.Where(part => part != ""));
        if (PriceNote.Text == "") PriceNote.Visibility = Visibility.Collapsed;
    }

    // The two buttons above the sessions.
    private void ByCategoryClicked(object sender, RoutedEventArgs e) => Group(true);
    private void BySessionClicked(object sender, RoutedEventArgs e) => Group(false);

    // Shows the sessions grouped by category, or all in one list.
    private void Group(bool grouped)
    {
        _flat = !grouped;
        if (_shown is { } s) DrawSessions(s);
    }

    // Shows another number of days.
    private void PeriodClicked(object sender, RoutedEventArgs e)
    {
        _days = (int)((FrameworkElement)sender).Tag;
        if (_all.TryGetValue(_days, out var all)) Draw(all);
    }

    // Shows tokens again instead of dollars. They are already there, so nothing is asked or read.
    private void TokensClicked(object sender, RoutedEventArgs e)
    {
        _cost = false;
        if (_read != null) Draw(_read);
    }

    // Shows dollars. The prices are read on the first such click of a day and kept, and again if a model without a price
    // has appeared. Until new ones are there, the ones from before are shown.
    private void CostClicked(object sender, RoutedEventArgs e)
    {
        bool switched = !_cost;
        _cost = true;
        if (_read == null) return;
        Draw(_read);
        bool newModel = _read.Unpriced?.Any(m => m.StartsWith("claude-", StringComparison.Ordinal) && !_asked.Contains(m)) == true;
        // Without a new model, a click on the already pressed button asks again only if the last try failed.
        bool oldDay = Settings.Current.PricesFetched?.Date != DateTime.Today;
        if (newModel || oldDay && (switched || _priceProblem != "")) FetchPrices();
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
            _asked.UnionWith(models);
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
    private string Measured => _cost ? "Estimated cost in $" : "Tokens";

    // The names of the chosen kinds as a list in words.
    private string ChosenNames()
    {
        var kinds = KindNames.Where((_, i) => _chosen[i]).ToList();
        return kinds.Count == 1 ? kinds[0] : $"{string.Join(", ", kinds.SkipLast(1))} and {kinds[^1]}";
    }

    // Writes the subtitle of a bar chart: what a bar and the number beside it stand for, and then "more".
    private void BarNote(TextBlock note, string more)
    {
        bool one = _chosen.Count(on => on) == 1;
        Subtitle(note, one ? "Each bar and its number show " : "Each bar shows ", (one ? "." : ". The number is their sum.") + more);
    }

    // Writes a subtitle with the chosen kinds in the middle, each in the colour it has in the bars, so that the subtitle
    // explains the colours. The letters are bold, because thin ones in dark grey would be hard to read.
    private void Subtitle(TextBlock note, string before, string after)
    {
        note.Inlines.Clear();
        note.Inlines.Add(new Run(before));
        var kinds = Enumerable.Range(0, KindNames.Length).Where(i => _chosen[i]).ToList();
        for (int n = 0; n < kinds.Count; n++)
        {
            if (n > 0) note.Inlines.Add(new Run(n == kinds.Count - 1 ? " and " : ", "));
            var word = new Run(KindNames[kinds[n]]) { FontWeight = FontWeights.SemiBold };
            // The blue has a version for text, which is darker in light colours.
            word.SetResourceReference(TextElement.ForegroundProperty, kinds[n] == 1 ? "AccentText" : $"Kind{kinds[n]}");
            note.Inlines.Add(word);
        }
        note.Inlines.Add(new Run(after));
    }

    // Only the chosen kinds of tokens.
    private Tokens Chosen(Tokens t) =>
        new(_chosen[0] ? t.Input : 0, _chosen[1] ? t.Output : 0, _chosen[2] ? t.CacheWrite : 0, _chosen[3] ? t.CacheRead : 0);

    // The same statistics with only the chosen kinds, the biggest models and sessions first again.
    private Statistics Chosen(Statistics s) => new(Chosen(s.Total),
        s.Models.Select(m => m with { Tokens = Chosen(m.Tokens), Days = m.Days.Select(Chosen).ToList() }).OrderByDescending(m => m.Tokens.Total).ToList(),
        s.Sessions.Select(x => x with { Tokens = Chosen(x.Tokens) }).OrderByDescending(x => x.Tokens.Total).ToList(),
        s.Days.Select(d => d with { Tokens = Chosen(d.Tokens) }).ToList());

    // The name shown for a session: that of the running one, else its title, else its folder.
    private static string NameOf(SessionUse x, IReadOnlyDictionary<string, string>? running)
    {
        if (running != null && running.TryGetValue(x.Id, out var name) && name != "") return name;
        string folder = System.IO.Path.GetFileName(x.Folder.TrimEnd('\\', '/'));
        return x.Title != "" ? x.Title : folder != "" ? folder : "Untitled session";
    }

    // A date as text, such as "28 December 2026", the same on every PC.
    private static string Date(DateTime day) => day.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);

    // What a model or some sessions used without a known price, of the chosen kinds.
    private Tokens MissingOf(string model) => _missing?.Models.FirstOrDefault(m => m.Model == model)?.Tokens ?? default;
    private Tokens MissingOf(IEnumerable<SessionUse> sessions)
    {
        if (_missing is not { Total.Total: > 0 } missing) return default;
        var ids = sessions.Select(x => x.Id).ToHashSet();
        return missing.Sessions.Where(x => ids.Contains(x.Id)).Aggregate(new Tokens(), (sum, one) => sum + one.Tokens);
    }

    // Fills a panel anew. If the keyboard was on one of its buttons, it goes to the new button with the same Tag, so that
    // someone who uses the keys does not lose their place.
    private static void KeepFocus(Panel panel, Action fill)
    {
        object? place = Keyboard.FocusedElement is FrameworkElement { Tag: { } tag } at && panel.IsAncestorOf(at) ? tag : null;
        fill();
        if (place != null) Inside(panel).FirstOrDefault(part => place.Equals(part.Tag))?.Focus();

        // Everything inside a part of the window, at any depth.
        static IEnumerable<FrameworkElement> Inside(FrameworkElement whole) =>
            LogicalTreeHelper.GetChildren(whole).OfType<FrameworkElement>().SelectMany(part => Inside(part).Prepend(part));
    }

    // The sessions, grouped by the categories Claude gave them. A click on a category opens it into its sessions. While
    // the user has not allowed that, or none has a category yet, the biggest sessions are listed by themselves.
    private void DrawSessions(Statistics s) => KeepFocus(Sessions, () => FillSessions(s));

    // The work of DrawSessions.
    private void FillSessions(Statistics s)
    {
        var names = RunningNames?.Invoke();
        bool allowed = Settings.Current.AiAssistance;
        var groups = s.Sessions.GroupBy(x => (allowed ? _categories.Of(x.Id) : null) ?? NoCategory)
            .Select(g => (Name: g.Key, Sessions: g.ToList(), Tokens: g.Aggregate(new Tokens(), (sum, one) => sum + one.Tokens)))
            // What has no category yet stands last.
            .OrderBy(g => g.Name == NoCategory).ThenByDescending(g => g.Tokens.Total).ToList();
        int missing = s.Sessions.Count(x => _categories.Of(x.Id) == null);
        int categories = groups.Count(g => g.Name != NoCategory);
        bool grouped = categories > 0 && !_flat;
        Grouping.Visibility = categories > 0 ? Visibility.Visible : Visibility.Collapsed;
        (ByCategory.IsChecked, BySession.IsChecked) = (grouped, !grouped);
        SessionsHeading.Text = !grouped ? $"{Measured} by session ({s.Sessions.Count})"
            : $"{Measured} by category ({categories}) and session ({s.Sessions.Count})";
        BarNote(SessionsNote, (!grouped ? $" The {MostSessions} biggest sessions are listed." : " Click a category to see its sessions.")
            + " A session includes its subagents.");

        CategorizePanel.Visibility = allowed ? Visibility.Visible : Visibility.Collapsed;
        CategorizeButton.Visibility = missing > 0 && !_redoing ? Visibility.Visible : Visibility.Collapsed;
        CategorizeButton.Content = _categorizing ? "Asking Claude Haiku…" : $"Categorize {missing} {(missing == 1 ? "session" : "sessions")}";
        RecategorizeButton.Visibility = categories > 0 || _redoing ? Visibility.Visible : Visibility.Collapsed;
        RecategorizeButton.Content = _redoing ? "Asking Claude Haiku…" : "Recategorize all";
        CategorizeButton.IsEnabled = RecategorizeButton.IsEnabled = !_categorizing;
        CategorizeNote.Text = _problem != "" ? _problem : _categories.Problem != "" ? _categories.Problem : missing > 0 ? Explanation : "";
        CategorizeNote.Visibility = CategorizeNote.Text == "" ? Visibility.Collapsed : Visibility.Visible;

        Sessions.Children.Clear();
        if (!grouped)
        {
            AddSessions(s.Sessions, s.Sessions.Select(x => x.Tokens.Total).DefaultIfEmpty().Max(), names, 0);
            return;
        }
        long most = groups.Max(g => g.Tokens.Total);
        foreach (var group in groups)
        {
            bool open = group.Name == _open;
            var line = Bar($"{(open ? "▾" : "▸")}  {group.Name} ({group.Sessions.Count})",
                $"{group.Name}\nClick to {(open ? "close" : "see the sessions")}", group.Tokens, most, MissingOf(group.Sessions));
            // A button that looks like any other line, so that the keyboard can open it too.
            var button = new Button { Style = (Style)Resources["OpenableLine"], Content = line, Tag = group.Name };
            System.Windows.Automation.AutomationProperties.SetName(button, $"{group.Name}, {group.Sessions.Count} sessions, {Amount(group.Tokens.Total, MissingOf(group.Sessions).Total)}, {(open ? "open" : "closed")}");
            button.Click += (_, _) =>
            {
                _open = open ? null : group.Name;
                DrawSessions(s);
            };
            Sessions.Children.Add(button);
            // The sessions of the opened category stand further in and are grey, like the processes of a program, with bars on the same scale as the categories.
            if (open) AddSessions(group.Sessions, most, names, 20);
        }
    }

    // Lines for the biggest of some sessions, and one line of text for the rest.
    private void AddSessions(IReadOnlyList<SessionUse> sessions, long most, IReadOnlyDictionary<string, string>? names, double indent)
    {
        foreach (var x in sessions.Take(MostSessions))
        {
            string name = NameOf(x, names);
            Sessions.Children.Add(Bar(name, $"{name}\n{x.Folder}", x.Tokens, most, MissingOf([x]), indent, part: indent > 0));
        }
        var rest = sessions.Skip(MostSessions).Aggregate(new Tokens(), (sum, one) => sum + one.Tokens);
        var unknown = MissingOf(sessions.Skip(MostSessions));
        if (rest.Total == 0 && unknown.Total == 0) return;
        var others = Words($"{sessions.Count - MostSessions} other sessions together: {Amount(rest.Total, unknown.Total)}", "SizeSmall", indent > 0 ? "Rest" : "Muted");
        others.Margin = new(indent, 4, 0, 4);
        others.ToolTip = Parts(rest, unknown);
        Sessions.Children.Add(others);
    }

    // The two buttons that ask Claude: about the sessions without a category, or about all of them.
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
        // To do all again means those of the longest period, because the others would lose their category.
        var sessions = all && _all.TryGetValue(Periods[^1], out var longest) ? longest.Sessions : s.Sessions;
        var waiting = sessions.Where(x => all || _categories.Of(x.Id) == null)
            .Select(x => new ToCategorize(x.Id, NameOf(x, names), System.IO.Path.GetFileName(UsageStats.ProjectOf(x.Folder).TrimEnd('\\')),
                string.Join(", ", x.WorkedIn)))
            .ToList();
        var redone = new Dictionary<string, string>();
        try
        {
            // Before anything is asked: new answers can only be kept together with the earlier ones.
            _categories.MakeSure();
            foreach (var batch in waiting.Chunk(Categorizer.MostAtOnce))
            {
                // Unticking the setting meanwhile stops before the next call.
                if (!Settings.Current.AiAssistance) return;
                var existing = all ? redone.Values.Distinct().Order().ToList() : _categories.Names;
                string reply = await Categorizer.AskAsync(Categorizer.Question(batch, existing), Categorizer.Instructions(Settings.Current.CategoryHints));
                var found = Categorizer.Answer(reply, batch);
                if (found.Count == 0) throw new InvalidOperationException("Claude's answer could not be understood. Try again.");
                if (all)
                    foreach (var (id, category) in found) redone[id] = category;
                else
                {
                    _categories.Add(found);
                    if (_shown is { } now)
                    {
                        DrawSessions(now);
                        DrawTimeline(now);
                    }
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
            if (_shown is { } latest)
            {
                DrawSessions(latest);
                DrawTimeline(latest);
            }
        }
    }

    // One line of a bar chart: the name, a bar as long as its share of the biggest with a piece for each kind of tokens, and
    // the number. The columns are the same in every bar chart, so that all bars start at the same place. A remark stands behind the name in a quieter colour. Name and number have the same colour. A "part" is a session below its category: grey, with a thin line as its bar, like one process of a program in the process list.
    private FrameworkElement Bar(string name, string about, Tokens tokens, long most, Tokens missing = default, double indent = 0, string remark = "", bool part = false)
    {
        var line = new Grid { Margin = new(0, 3, 0, 3), Background = System.Windows.Media.Brushes.Transparent };
        line.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star), MaxWidth = 380 });
        line.ColumnDefinitions.Add(new() { Width = new(1.15, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new() { Width = new(5.5 * Settings.Current.FontSize) });
        line.ToolTip = $"{about}{(remark == "" ? "" : $"\n{char.ToUpperInvariant(remark[0])}{remark[1..]}, counting the last {_days} days")}\n{Parts(tokens, missing)}";

        var label = Words(name, "SizeSmall", part ? "Rest" : "Text");
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.Margin = new(indent, 0, 10, 0);
        if (remark != "")
        {
            var quiet = new System.Windows.Documents.Run($"  ·  {remark}");
            quiet.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Muted");
            label.Inlines.Add(quiet);
        }
        line.Children.Add(label);

        // A column for each kind, as wide as its share, and one for the empty room behind the bar. A kind that is there
        // at all keeps a sliver that can be seen.
        var room = new Grid { VerticalAlignment = VerticalAlignment.Center };
        long[] counts = [tokens.Input, tokens.Output, tokens.CacheWrite, tokens.CacheRead];
        for (int i = 0; i < counts.Length; i++)
        {
            room.ColumnDefinitions.Add(new() { Width = new(most > 0 ? (double)counts[i] / most : 0, GridUnitType.Star), MinWidth = counts[i] > 0 ? 2 : 0 });
            var piece = new Border { Height = part ? 2 : 8 };
            piece.SetResourceReference(Border.BackgroundProperty, $"Kind{i}");
            Grid.SetColumn(piece, i);
            room.Children.Add(piece);
        }
        room.ColumnDefinitions.Add(new() { Width = new(most > 0 ? 1 - (double)tokens.Total / most : 1, GridUnitType.Star) });
        Grid.SetColumn(room, 1);
        line.Children.Add(room);

        var number = Words(Amount(tokens.Total, missing.Total).Replace("$", ""), "SizeSmall", part ? "Rest" : "Text");
        number.TextAlignment = TextAlignment.Right;
        Grid.SetColumn(number, 2);
        line.Children.Add(number);
        return line;
    }

    // The line chart of all models together.
    private void DrawDays(Statistics s)
    {
        // With one kind chosen the line has that kind's colour, as in the bars; with several it has the colour of the
        // text, because it is their sum.
        bool one = _chosen.Count(on => on) == 1;
        string ink = one ? $"Kind{Array.IndexOf(_chosen, true)}" : "Text";
        ChartHeading.Text = $"{Measured} by day";
        string rest = $" for each of the last {_days} days, all models together. The shaded end is today, which is not over yet. Point at it for one day's numbers.";
        // Without any known price there is no line, because it would say that everything was free.
        bool unknown = s.Total.Total == 0 && _missing is { Total.Total: > 0 };
        // The names have a colour only if the line has it too. A sum is one line in the colour of the text.
        if (unknown) ChartNote.Text = "There is nothing to draw, because no price is known for what was used.";
        else if (one) Subtitle(ChartNote, "The line shows ", rest);
        else ChartNote.Text = $"The line is the sum of {ChosenNames()}{rest}";
        // Days on which only models without a price were used get a gap, not a zero.
        var gaps = Enumerable.Range(0, s.Days.Count).Where(day => s.Days[day].Tokens.Total == 0 && _missing?.Days[day].Tokens.Total > 0).ToHashSet();
        if (gaps.Count > 0 && !unknown) ChartNote.Inlines.Add(new Run(" Where the line is missing, the price is not known."));
        // The name tells it apart from the lines of the chart below, which are one model each.
        var line = new ChartLine("All models", s.Days.Select(d => d.Tokens.Total).ToList(), ink, 2, [], 0, s.Days.Count - 1, gaps, NameAtEnd: true);
        _byDay.Show(s.Days.Select(d => d.Day).ToList(), unknown ? [] : [line], [], OnGrid, day => Parts(s.Days[day].Tokens, _missing?.Days[day].Tokens ?? default));
    }

    // How each family of models is drawn: the bigger the models, the stronger the line. Others get a mixed pattern.
    private static (double Thickness, double[] Dashes, string Words) LineOf(string family) => family switch
    {
        "Haiku" => (2.5, [0, 2], "dotted"),
        "Sonnet" => (2, [5, 2.5], "dashed"),
        "Opus" => (2, [], "solid"),
        "Fable" => (4.5, [], "thick"),
        _ => (1.5, [6, 2, 1, 2], "dashes and dots"),
    };

    // The line chart with a line for each model. The newest version of each family is blue, older ones have the colour of
    // the text, and a vertical line stands where a newer version took over.
    private void DrawModelDays(Statistics all, Statistics s)
    {
        var newest = ModelVersions.Newest(all.Models);
        var switches = ModelVersions.Switches(all.Models);
        var used = all.Models.ToDictionary(m => m.Model, ModelVersions.Used);
        int last = s.Days.Count - 1;
        var lines = new List<ChartLine>();
        // Older versions first, so that the blue lines lie on top.
        foreach (var m in s.Models.OrderBy(m => newest.Contains(m.Model)))
        {
            // Without a price or any of the chosen kinds there is nothing to draw.
            if (used[m.Model] is not var (from, to) || m.Tokens.Total == 0) continue;
            var (thickness, dashes, _) = LineOf(ModelVersion.Of(m.Model).Family);
            // One day more on each side, so that the line rises from zero and returns to it.
            lines.Add(new(ModelName(m.Model), m.Days.Select(d => d.Total).ToList(), newest.Contains(m.Model) ? "Accent" : "Text",
                thickness, dashes, Math.Max(0, from - 1), Math.Min(last, to + 1)));
        }

        ModelDaysHeading.Text = $"{Measured} by model and day";
        var families = s.Models.Where(m => m.Tokens.Total > 0).Select(m => ModelVersion.Of(m.Model).Family).Distinct()
            // From the smallest models to the biggest; unknown ones last.
            .OrderBy(f => Array.IndexOf(["Haiku", "Sonnet", "Opus", "Fable"], f) is var place && place < 0 ? 9 : place)
            .Select(f => $"{f} is {LineOf(f).Words}").ToList();
        // The kinds have no colours here, because blue already means the newest version in this chart.
        ModelDaysNote.Text = $"Each line is one model: its {ChosenNames()} per day. {string.Join(", ", families)}. "
            + "Blue is the newest version you used of each"
            + (lines.Any(l => l.Ink == "Text") ? $", {(Theme.IsDark ? "white" : "black")} an older one" : "") + "."
            + (switches.Count > 0 ? " A dotted vertical line marks where a newer version replaced an older one." : "") + " The shaded end is today, which is not over yet.";

        _byModel.Show(s.Days.Select(d => d.Day).ToList(), lines, switches.Select(x => new ChartMark(x.Day, $"{x.From} → {x.To[(x.To.LastIndexOf(' ') + 1)..]}")).ToList(), OnGrid, day =>
        {
            var there = s.Models.Where(m => m.Days[day].Total > 0).OrderByDescending(m => m.Days[day].Total).Select(m => $"{ModelName(m.Model)}: {Amount(m.Days[day].Total)}")
                .Concat(_missing?.Models.Where(m => m.Days[day].Total > 0).Select(m => $"{ModelName(m.Model)}: {NoPrice}") ?? []).ToList();
            return there.Count == 0 ? "Nothing used" : string.Join("\n", there);
        });
    }

    // The two buttons above the timeline.
    private void TimelineByCategoryClicked(object sender, RoutedEventArgs e) => GroupTimeline(true);
    private void TimelineBySessionClicked(object sender, RoutedEventArgs e) => GroupTimeline(false);

    // Shows a strip for each category in the timeline, or for each of the biggest sessions.
    private void GroupTimeline(bool grouped)
    {
        _flatTimeline = !grouped;
        if (_shown is { } s) DrawTimeline(s);
    }

    // The timeline: a strip for each category, with blocks on the days it was worked on, as high as its use on such a day. So the
    // area of the blocks stands for everything the category used. The same for single sessions if the user wants that or none has
    // a category. Only the biggest are shown, and the first sentence says how much of the total they are.
    private void DrawTimeline(Statistics s)
    {
        bool categories = Settings.Current.AiAssistance && s.Sessions.Any(x => _categories.Of(x.Id) != null), grouped = categories && !_flatTimeline;
        TimelineGrouping.Visibility = categories ? Visibility.Visible : Visibility.Collapsed;
        (TimelineByCategory.IsChecked, TimelineBySession.IsChecked) = (grouped, !grouped);

        var days = s.Days.Select(d => d.Day).ToList();
        var names = RunningNames?.Invoke();
        var sessions = s.Sessions.ToDictionary(x => x.Id);
        // For sessions, each is a group of its own, named by its number.
        var all = CategorySpans.Of(s.Sessions, grouped ? _categories.Of : id => id, NoCategory, MissingOf);
        var spans = CategorySpans.Biggest(all, TimelineShare, MostRows);
        // The sessions without a category are a row, but not a category.
        int count = all.Count(c => c.Name != NoCategory), shown = spans.Count(c => c.Name != NoCategory);
        TimelineHeading.Text = $"{Measured} by {(grouped ? "category" : "session")} over time ({(shown == count ? "" : $"{shown} of ")}{count})";
        double most = spans.Select(c => c.PerDay).DefaultIfEmpty().Max();
        Subtitle(TimelineNote, $"{Share()}The blocks of a {(grouped ? "category" : "session")} stand on the days you worked on it, and a thin line connects them. Their height is the average of these days for ",
            $", so their area stands for the total. The highest is {Amount((long)most)} a day. The shaded end is today, which is not over yet. Point at a row for its numbers.");
        _timeline.Show(days, spans.Select(c => new TimelineStrip(NameFor(c), Amount(c.Tokens.Total, c.Missing.Total), c.Runs, c.Tokens.Total > 0 ? c.PerDay : null,
            [("Kind0", c.Tokens.Input), ("Kind1", c.Tokens.Output), ("Kind2", c.Tokens.CacheWrite), ("Kind3", c.Tokens.CacheRead)], About(c))).ToList());

        // How much of the total the rows are, such as "The 15 biggest sessions make up 45% of the total (79 M of 176 M)." Rounded
        // down, so that it never says 100% while something is missing.
        string Share()
        {
            long part = spans.Sum(c => c.Tokens.Total), whole = all.Sum(c => c.Tokens.Total);
            if (whole == 0 || spans.Count == all.Count) return "";
            string kind = grouped ? shown == 1 ? "category" : "categories" : shown == 1 ? "session" : "sessions";
            var rows = new List<string>();
            if (shown > 0) rows.Add(shown == 1 ? $"the biggest {kind}" : $"the {shown} biggest {kind}");
            if (spans.Count > shown) rows.Add("the sessions not categorized yet");
            string who = string.Join(" and ", rows);
            return $"{char.ToUpperInvariant(who[0])}{who[1..]} {(spans.Count == 1 && shown == 1 ? "makes" : "make")} up {(int)(100.0 * part / whole)}% of the total ({Amount(part)} of {Amount(whole)}). ";
        }
        string NameFor(CategorySpan c) => grouped ? c.Name : NameOf(sessions[c.Name], names);
        // The text of the note: what it is, when, how much per day, and how much in total.
        string About(CategorySpan c)
        {
            string from = Day(c.From), to = Day(c.To);
            string when = c.Length == 1 ? $"Only {from}" : $"{char.ToUpperInvariant(from[0])}{from[1..]} to {to}: used on {(c.DaysUsed == c.Length ? "all" : c.DaysUsed)} of {c.Length} days";
            string what = grouped ? $"{c.Sessions} {(c.Sessions == 1 ? "session" : "sessions")}" : sessions[c.Name].Folder;
            string average = c.Tokens.Total > 0 && c.Length > 1 ? $"\nAverage of the days used: {Amount((long)c.PerDay)}" : "";
            return $"{NameFor(c)}\n{when}{(what == "" ? "" : $"\n{what}")}{average}\n{Parts(c.Tokens, c.Missing)}";
        }
        string Day(int day) => day == days.Count - 1 ? "today" : days[day].ToString("d MMMM", CultureInfo.InvariantCulture);
    }

    // A text in one of the app's sizes and colours, which follow the settings.
    internal static TextBlock Words(string text, string size, string colour)
    {
        var block = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
        block.SetResourceReference(TextBlock.FontSizeProperty, size);
        block.SetResourceReference(TextBlock.ForegroundProperty, colour);
        return block;
    }

    // The total and the chosen kinds in it, for a tooltip.
    private string Parts(Tokens t, Tokens missing)
    {
        if (t.Total == 0 && missing.Total > 0) return "Price not known";
        var parts = new[] { ("Input", t.Input, missing.Input), ("Output", t.Output, missing.Output), ("Cache write", t.CacheWrite, missing.CacheWrite), ("Cache read", t.CacheRead, missing.CacheRead) }
            .Where((_, i) => _chosen[i]).Select(p => $"{p.Item1} {Amount(p.Item2, p.Item3)}");
        return $"{Amount(t.Total)}{(_cost ? "" : " tokens")}\n{string.Join("\n", parts)}{(missing.Total > 0 ? "\nWithout models whose price is not known" : "")}";
    }

    private const string NoPrice = "price not known";

    // An amount as shown: tokens, or in the cost view dollars. A dash if nothing of it has a known price ("missing" tokens),
    // because "$0" would say that it was free.
    private string Amount(long n, long missing = 0) => !_cost ? Short(n) : n == 0 && missing > 0 ? "–" : Money(n);

    // A number beside the grid of a line chart. Those are round, so only a few dollars or less need a decimal.
    private string OnGrid(long n) => _cost ? (n / 1e6).ToString("#,0.###") : Short(n);

    // Millionths of a dollar as money, in whole dollars.
    private static string Money(long millionths) => millionths switch
    {
        0 => "$0",
        < 1_000_000 => "<$1",
        _ => $"${millionths / 1e6:N0}",
    };

    // An amount for a tooltip: tokens in full, dollars as everywhere.
    private string Exact(long n, long missing) => _cost && n == 0 && missing > 0 ? "Price not known" : _cost ? Money(n) : $"{n:N0} tokens";

    // A large number in a few characters, such as 1.2 M.
    private static string Short(long n) => n switch
    {
        >= 999_500_000 => $"{n / 1e9:0.##} B",
        >= 999_500 => $"{n / 1e6:0.#} M",
        >= 1000 => $"{n / 1e3:0.#} K",
        _ => n.ToString(),
    };

    // The name of a model as people write it, such as "Opus 5.6".
    private static string ModelName(string model) => ModelVersion.Of(model).Name;
}
