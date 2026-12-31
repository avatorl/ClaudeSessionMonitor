// Draws a line chart over the days of the statistics: a grid, one or more lines, names at the right end, and a note that
// follows the mouse while it is between the axes. Used for the use by day and for the use by model and day.
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace VitalSignsStrip;

// One line: a value for each day, its colour (a name from Theme), its thickness and its pattern of dashes. It is drawn from
// day "From" to day "To", with a gap at the days that "Unknown" names, whose value is not known. With a name, the name stands
// to the right of the chart: in a list with those of the other lines, or, with "NameAtEnd", right where the line ends.
public sealed record ChartLine(string Name, IReadOnlyList<long> Values, string Ink, double Thickness, double[] Dashes, int From, int To, IReadOnlySet<int>? Unknown = null, bool NameAtEnd = false)
{
    // Whether the line has a value on this day.
    public bool IsThere(int day) => day >= From && day <= To && Unknown?.Contains(day) != true;
}

// A dotted vertical line between two days, with its meaning above it.
public sealed record ChartMark(double Day, string Meaning);

// The chart itself, on a canvas of a view.
public sealed class LineChart
{
    // Where the days begin, counted from the left. The timeline below the line charts uses it too.
    public const double LeftEdge = 52;
    private const double Bottom = 22, SmallestRight = 10, Sample = 30;

    private readonly Canvas _canvas;
    private readonly double _height;
    private IReadOnlyList<DateOnly> _days = [];
    private IReadOnlyList<ChartLine> _lines = [];
    private IReadOnlyList<ChartMark> _marks = [];
    private Func<long, string> _amount = n => n.ToString();
    private Func<int, string> _about = _ => "";
    // The space kept at the top and right, how much of the latter this chart needs itself, and the value at the top of the grid.
    private double _above, _right, _needed, _top = 1;
    // The chart above or below this one, whose days stand at the same places.
    private LineChart? _partner;
    // The parts that follow the mouse.
    private Line? _pointer;
    private Border? _note;
    private readonly List<(ChartLine Line, Ellipse Dot)> _dots = [];

    // Draws on this canvas, at the width it has. Its height is the smallest one; many names or marks make it higher.
    public LineChart(Canvas canvas)
    {
        (_canvas, _height) = (canvas, canvas.Height);
        canvas.SizeChanged += (_, e) => { if (e.WidthChanged) Draw(); };
        canvas.MouseMove += Pointed;
        canvas.MouseLeave += (_, _) => Point(false);
    }

    // The room kept at the right of the days, known once the chart was drawn.
    public double Right => _right;

    // Lines up the days of two charts of the same width and period, so that a day stands at the same place in both. Each then
    // keeps as much space at the right as the one that needs more.
    public static void LineUp(LineChart one, LineChart other) => (one._partner, other._partner) = (other, one);

    // The last day is today. "amount" writes a value as text, and "about" gives the note for a day.
    public void Show(IReadOnlyList<DateOnly> days, IReadOnlyList<ChartLine> lines, IReadOnlyList<ChartMark> marks, Func<long, string> amount, Func<int, string> about)
    {
        (_days, _lines, _marks, _amount, _about) = (days, lines, marks, amount, about);
        Draw();
        // Other names can need more or less space than before, and the other chart follows.
        if (_partner != null && _partner._right != _right) _partner.Draw();
    }

    // Where a day and a value are in the chart.
    private double X(double day) => LeftEdge + day * (_canvas.ActualWidth - LeftEdge - _right) / (_days.Count - 1);
    private double Y(double value) => _above + (1 - value / _top) * (_canvas.Height - _above - Bottom);

    // Draws everything anew: the grid with its numbers and dates, the marks, the lines and their names.
    private void Draw()
    {
        _canvas.Children.Clear();
        _dots.Clear();
        (_pointer, _note) = (null, null);
        if (_days.Count < 2) return;

        // The name of a blue line is blue, too. The names need room at the right, and each mark a line of text at the top.
        var all = _lines.Where(l => l.Name != "").Select(l => (Line: l, Text: Words(l.Name, l.Ink == "Accent" ? "AccentText" : "Text"))).ToList();
        double row = Settings.Current.FontSize + 3;
        _needed = SmallestRight;
        foreach (var (line, text) in all)
        {
            text.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            _needed = Math.Max(_needed, (line.NameAtEnd ? 16 : Sample + 16) + text.DesiredSize.Width);
        }
        var names = all.Where(n => !n.Line.NameAtEnd).ToList();
        // The text of a mark stands to the right of its line, so the last ones may need more room there.
        var meanings = _marks.Select(m => Words(m.Meaning, "Muted")).ToList();
        foreach (var text in meanings)
        {
            text.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            _needed = Math.Max(_needed, text.DesiredSize.Width + 8);
        }
        _right = Math.Max(_needed, _partner?._needed ?? 0);
        // Marks are in the order of their days. One whose text would reach the next line stands a level higher than that
        // one, with a longer line. So no text covers another text or a line, however many marks there are.
        var levels = new int[_marks.Count];
        for (int i = _marks.Count - 1; i >= 0; i--)
            for (int later = i + 1; later < _marks.Count; later++)
                if (X(_marks[later].Day) < X(_marks[i].Day) + meanings[i].DesiredSize.Width + 14) levels[i] = Math.Max(levels[i], levels[later] + 1);
        int rows = levels.Length == 0 ? 0 : levels.Max() + 1;
        _above = 8 + rows * row;
        _canvas.Height = Math.Max(_height + rows * row, _above + names.Count * row + Bottom);
        if (_canvas.ActualWidth <= LeftEdge + _right) return;

        // The top of the grid is the next round number above the highest value, so that the grid lines read easily.
        long peak = Math.Max(1, _lines.SelectMany(l => l.Values).DefaultIfEmpty(1).Max());
        double unit = Math.Pow(10, Math.Floor(Math.Log10(peak)));
        _top = unit * new[] { 1, 1.2, 1.6, 2, 3, 4, 6, 8, 10 }.First(step => step * unit >= peak);
        // The last piece leads to today, which is not over yet, so the line nearly always seems to fall there. It is shaded.
        var unfinished = new Rectangle { Width = X(_days.Count - 1) - X(_days.Count - 2), Height = _canvas.Height - Bottom - _above };
        unfinished.SetResourceReference(Shape.FillProperty, "Badge");
        unfinished.Opacity = 0.5;
        Place(unfinished, X(_days.Count - 2), _above);
        foreach (double part in new[] { 0, 0.5, 1 })
        {
            double y = Y(_top * part);
            Add(new Line { X1 = LeftEdge, X2 = _canvas.ActualWidth - _right, Y1 = y, Y2 = y, StrokeThickness = 1 }, "Line");
            // Without a line, a number beside the grid would have no meaning.
            if (_lines.Count == 0) continue;
            var value = Words(_amount((long)(_top * part)), "Muted");
            value.Width = LeftEdge - 8;
            value.TextAlignment = TextAlignment.Right;
            Place(value, 0, y - 9);
        }

        foreach (var (x, date) in Dates(_days, day => X(day)))
            Place(date, Math.Min(x - date.Width / 2, _canvas.ActualWidth - date.Width), _canvas.Height - Bottom + 4);

        // The marks: a dotted line, with the text beside its upper end.
        for (int i = 0; i < _marks.Count; i++)
        {
            double x = X(_marks[i].Day), y = (rows - 1 - levels[i]) * row;
            Add(new Line { X1 = x, X2 = x, Y1 = y + 3, Y2 = _canvas.Height - Bottom, StrokeThickness = 1.5, StrokeDashArray = [1, 3] }, "Muted");
            Place(meanings[i], x + 6, y);
        }

        foreach (var line in _lines)
        {
            Polyline? drawn = null;
            for (int day = line.From; day <= line.To; day++)
            {
                // After a gap, a new piece begins.
                if (!line.IsThere(day))
                {
                    drawn = null;
                    continue;
                }
                if (drawn == null)
                {
                    drawn = new() { StrokeLineJoin = PenLineJoin.Round };
                    Style(drawn, line);
                    Add(drawn, line.Ink);
                }
                drawn.Points.Add(new(X(day), Y(line.Values[day])));
            }
        }

        // The names are spread over the whole height of the chart, in the order in which their lines end. A short piece of
        // the line in front of each name shows which is which.
        double share = (_canvas.Height - _above - Bottom) / Math.Max(1, names.Count);
        int next = 0;
        foreach (var (line, text) in names.OrderByDescending(n => n.Line.Values[^1]).ThenByDescending(n => n.Line.Values.Sum()))
        {
            double left = _canvas.ActualWidth - _right + 10, y = _above + (next++ + 0.5) * share - row / 2;
            var sample = new Line { X1 = left, X2 = left + Sample - 4, Y1 = y + row / 2, Y2 = y + row / 2 };
            Style(sample, line);
            Add(sample, line.Ink);
            Place(text, left + Sample + 2, y);
        }

        // A name at the end of its line stands at the height of the last value that is known, but never over the dates below.
        foreach (var (line, text) in all.Except(names))
        {
            int last = Enumerable.Range(0, _days.Count).LastOrDefault(line.IsThere, -1);
            if (last < 0) continue;
            double height = text.DesiredSize.Height;
            Place(text, _canvas.ActualWidth - _right + 10, Math.Clamp(Y(line.Values[last]) - height / 2, 0, _canvas.Height - Bottom - height));
        }

        _pointer = new Line { Y1 = _above, Y2 = _canvas.Height - Bottom, StrokeThickness = 1, Visibility = Visibility.Hidden };
        Add(_pointer, "Muted");
        foreach (var line in _lines)
        {
            var dot = new Ellipse { Width = 9, Height = 9, Visibility = Visibility.Hidden };
            dot.SetResourceReference(Shape.FillProperty, line.Ink);
            _canvas.Children.Add(dot);
            _dots.Add((line, dot));
        }
        _note = Note();
        _canvas.Children.Add(_note);
    }

    // The dates below a chart, each with the place of its middle: one every week, or every day if there are few, counted back from
    // today. Fewer if they would touch. "x" tells where a day stands.
    internal static IEnumerable<(double X, TextBlock Date)> Dates(IReadOnlyList<DateOnly> days, Func<int, double> x)
    {
        int unitOfDays = days.Count <= 14 ? 1 : 7, every = unitOfDays;
        while (every < days.Count && x(every) - x(0) < 4.2 * Settings.Current.FontSize) every += unitOfDays;
        for (int day = days.Count - 1; day >= 0; day -= every)
        {
            var date = Words(day == days.Count - 1 ? "today" : days[day].ToString("d MMM", CultureInfo.InvariantCulture), "Muted");
            date.Width = 60;
            date.TextAlignment = TextAlignment.Center;
            yield return (x(day), date);
        }
    }

    // The note that follows the mouse, still hidden and empty. Its text is in the TextBlock inside.
    internal static Border Note()
    {
        var note = new Border { CornerRadius = new(4), Padding = new(8, 5, 8, 5), Visibility = Visibility.Hidden, IsHitTestVisible = false, BorderThickness = new(1) };
        note.SetResourceReference(Border.BackgroundProperty, "Menu");
        note.SetResourceReference(Border.BorderBrushProperty, "Line");
        note.Child = Words("", "Text");
        return note;
    }

    // Marks the day nearest to the mouse and says what was used on it. Only between the axes: over the names at the right,
    // the numbers at the left or the texts above and below, there is no note.
    private void Pointed(object sender, MouseEventArgs e)
    {
        if (_pointer == null || _note == null) return;
        var mouse = e.GetPosition(_canvas);
        if (!IsInside(mouse))
        {
            Point(false);
            return;
        }
        double step = (_canvas.ActualWidth - LeftEdge - _right) / (_days.Count - 1);
        int day = Math.Clamp((int)Math.Round((mouse.X - LeftEdge) / step), 0, _days.Count - 1);
        double x = X(day);
        _pointer.X1 = _pointer.X2 = x;
        ((TextBlock)_note.Child).Text = $"{_days[day].ToString("dddd, d MMMM", CultureInfo.InvariantCulture)}{(day == _days.Count - 1 ? " (today, so far)" : "")}\n{_about(day)}";
        _note.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        // Beside the pointer, on the side that has room.
        double width = _note.DesiredSize.Width;
        Canvas.SetLeft(_note, x + 10 + width <= _canvas.ActualWidth ? x + 10 : Math.Max(0, x - 10 - width));
        Canvas.SetTop(_note, _above);
        Point(true);
        foreach (var (line, dot) in _dots)
        {
            Canvas.SetLeft(dot, x - 4.5);
            Canvas.SetTop(dot, Y(line.Values[day]) - 4.5);
            // A line that is not there on this day has no dot.
            if (!line.IsThere(day)) dot.Visibility = Visibility.Hidden;
        }
    }

    // Whether a place is in the area of the lines. A few pixels more, so that the first and last day are easy to hit.
    private bool IsInside(Point place) => place.X >= LeftEdge - 4 && place.X <= _canvas.ActualWidth - _right + 4
        && place.Y >= _above - 4 && place.Y <= _canvas.Height - Bottom + 4;

    // Shows or hides what follows the mouse.
    private void Point(bool on)
    {
        if (_pointer == null || _note == null) return;
        _pointer.Visibility = _note.Visibility = on ? Visibility.Visible : Visibility.Hidden;
        foreach (var (_, dot) in _dots) dot.Visibility = _note.Visibility;
    }

    // Gives a line its thickness and its pattern of dashes or dots.
    private static void Style(Shape shape, ChartLine line)
    {
        shape.StrokeThickness = line.Thickness;
        if (line.Dashes.Length == 0) return;
        shape.StrokeDashArray = new(line.Dashes);
        // A dash without length and with round ends is a round dot.
        if (line.Dashes[0] == 0) shape.StrokeDashCap = PenLineCap.Round;
    }

    // Adds a line or dot in a colour of the theme. It follows when the user switches between dark and light.
    private void Add(Shape shape, string ink)
    {
        shape.SetResourceReference(Shape.StrokeProperty, ink);
        _canvas.Children.Add(shape);
    }

    // Adds something at a place, counted from the top left corner of the chart.
    private void Place(UIElement element, double left, double top)
    {
        Canvas.SetLeft(element, left);
        Canvas.SetTop(element, top);
        _canvas.Children.Add(element);
    }

    // A small text in a colour of the theme.
    private static TextBlock Words(string text, string colour) => StatisticsView.Words(text, "SizeSmall", colour);
}
