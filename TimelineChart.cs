// Draws the timeline at the end of the Claude Usage view: a strip for each category of sessions, or for each session, with a block for each run of days
// it was worked on, as high as its use on such a day, and a thin line that connects the blocks. Its days stand below those of the line charts above it.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using VitalSignsStrip.Core;

namespace VitalSignsStrip;

// One strip: its name, its total as text, the runs of days it stands on, the use per day that gives its height, the pieces it is made
// of (a colour's name from Theme, and the amount) and the text for the note at the mouse. Without a known "PerDay" it is only a
// dotted line.
public sealed record TimelineStrip(string Name, string Total, IReadOnlyList<DayRun> Runs, double? PerDay, IReadOnlyList<(string Ink, long Amount)> Pieces, string About);

public sealed class TimelineChart
{
    // The height of the highest strip, the least height of any, and the empty room below each.
    private const double Highest = 96, Least = 2, Gap = 10;

    private readonly Canvas _canvas;
    private readonly LineChart _above;
    private IReadOnlyList<DateOnly> _days = [];
    private IReadOnlyList<TimelineStrip> _strips = [];
    // Where each row begins and ends, from top to bottom, for the note at the mouse.
    private readonly List<(double Top, double Bottom, TimelineStrip Strip)> _rows = [];
    private Border? _note;
    private Rectangle? _band;

    // Draws on this canvas, at the width it has. "above" is a line chart of the same width and period; the days have the same
    // place here as there.
    public TimelineChart(Canvas canvas, LineChart above)
    {
        (_canvas, _above) = (canvas, above);
        canvas.SizeChanged += (_, e) => { if (e.WidthChanged) Draw(); };
        canvas.MouseMove += Pointed;
        canvas.MouseLeave += (_, _) => Point(false);
    }

    // The last day is today. Call it after the line chart was drawn, because that one decides how much room is left at the right.
    public void Show(IReadOnlyList<DateOnly> days, IReadOnlyList<TimelineStrip> strips)
    {
        (_days, _strips) = (days, strips);
        Draw();
    }

    // Draws everything anew.
    private void Draw()
    {
        _canvas.Children.Clear();
        _rows.Clear();
        (_note, _band) = (null, null);
        if (_days.Count < 2 || _strips.Count == 0)
        {
            _canvas.Height = 0;
            return;
        }

        // In a line chart a day is a point. Here it needs a width, so the same range is divided into equal parts, one for each day.
        // The point of a day in the charts above is always within its part.
        double left = LineChart.LeftEdge, right = _canvas.ActualWidth - _above.Right, day = (right - left) / _days.Count;
        double text = Settings.Current.FontSize + 5, most = _strips.Max(s => s.PerDay ?? 0);
        double HeightOf(TimelineStrip s) => s.PerDay is { } use && most > 0 ? Math.Max(Least, use / most * Highest) : Least;
        double dates = Settings.Current.FontSize + 12, top = dates, end = top + _strips.Sum(s => text + HeightOf(s) + Gap);
        _canvas.Height = end + dates;
        if (day <= 0) return;

        // Today is not over yet, so it is shaded as in the charts above.
        var unfinished = new Rectangle { Width = day, Height = end - top, Opacity = 0.5 };
        unfinished.SetResourceReference(Shape.FillProperty, "Badge");
        Place(unfinished, right - day, top);
        // The row at the mouse is shaded, too.
        _band = new Rectangle { Width = right - left, Opacity = 0.5, Visibility = Visibility.Hidden };
        _band.SetResourceReference(Shape.FillProperty, "Badge");
        Place(_band, left, top);

        // The dates stand above and below, because the chart can be higher than the window.
        foreach (double y in new[] { 0, end + 4 })
            foreach (var (x, date) in LineChart.Dates(_days, i => left + i * (right - left) / (_days.Count - 1)))
                Place(date, Math.Min(x - date.Width / 2, _canvas.ActualWidth - date.Width), y);

        foreach (var strip in _strips)
        {
            double height = HeightOf(strip), start = left + strip.Runs[0].From * day, foot = Whole(top + text + height);
            // A faint line through the whole row, on which the strip stands, leads the eye to the dates.
            var ground = new Line { X1 = left, X2 = right, Y1 = foot, Y2 = foot, StrokeThickness = 1 };
            ground.SetResourceReference(Shape.StrokeProperty, "Line");
            _canvas.Children.Add(ground);

            // A stronger line connects the blocks across the days without use, so that they can be seen to belong together. It lies
            // behind them, on the same ground.
            if (strip.Runs.Count > 1)
            {
                var link = new Border { Width = left + strip.Runs[^1].From * day - start, Height = 1, UseLayoutRounding = true };
                link.SetResourceReference(Border.BackgroundProperty, "Muted");
                Place(link, start, foot - 1);
            }
            foreach (var run in strip.Runs) Block(strip, left + run.From * day, run.Length * day, foot, height);
            // The name begins where the strip begins, or further to the left if it would not fit there. The total is quieter. A
            // very long name is shortened, but never the total.
            var (name, total) = (StatisticsView.Words(strip.Name, "SizeSmall", "Text"), StatisticsView.Words($"  ·  {strip.Total}", "SizeSmall", "Muted"));
            total.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            (name.TextTrimming, name.MaxWidth) = (TextTrimming.CharacterEllipsis, Math.Max(0, _canvas.ActualWidth - left - total.DesiredSize.Width));
            var label = new StackPanel { Orientation = Orientation.Horizontal, Children = { name, total } };
            label.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            Place(label, Math.Max(left, Math.Min(start, _canvas.ActualWidth - label.DesiredSize.Width)), top + (text - label.DesiredSize.Height) / 2);

            _rows.Add((top, foot + Gap / 2, strip));
            top = foot + Gap;
        }

        // A long folder name goes on in the next line if the window is narrow.
        _note = LineChart.Note();
        var words = (TextBlock)_note.Child;
        (words.TextWrapping, words.MaxWidth) = (TextWrapping.Wrap, Math.Max(0, _canvas.ActualWidth - 20));
        _canvas.Children.Add(_note);
    }

    // Draws the block of one run of days, with its left edge and its foot at this place.
    private void Block(TimelineStrip strip, double start, double width, double foot, double height)
    {
        if (strip.PerDay == null)
        {
            var unknown = new Line { X1 = start, X2 = start + width, Y1 = foot - 1, Y2 = foot - 1, StrokeThickness = Least, StrokeDashArray = [1, 2] };
            unknown.SetResourceReference(Shape.StrokeProperty, "Muted");
            _canvas.Children.Add(unknown);
            return;
        }
        // The kinds stand on top of each other in the order of the cards, each as high as its share. The upper ones are drawn
        // first and reach down to the ground behind the others, so that rounding never leaves a gap between two of them.
        double sum = strip.Pieces.Sum(p => p.Amount), reached = sum;
        foreach (var (ink, amount) in strip.Pieces.Where(p => p.Amount > 0).Reverse())
        {
            double high = Math.Max(Whole(reached / sum * height), 1);
            reached -= amount;
            var piece = new Border { Width = Math.Max(2, width), Height = high, UseLayoutRounding = true };
            piece.SetResourceReference(Border.BackgroundProperty, ink);
            Place(piece, start, foot - high);
        }
    }

    // Says what is known about the category in whose row the mouse is. Only between the axes, as in the line charts.
    private void Pointed(object sender, MouseEventArgs e) => PointAt(e.GetPosition(_canvas));

    // The work of Pointed, for a place in the chart.
    private void PointAt(Point mouse)
    {
        if (_note == null || _band == null) return;
        var row = _rows.FirstOrDefault(r => mouse.Y >= r.Top && mouse.Y < r.Bottom);
        if (row.Strip == null || mouse.X < LineChart.LeftEdge || mouse.X > _canvas.ActualWidth - _above.Right)
        {
            Point(false);
            return;
        }
        (_band.Height, ((TextBlock)_note.Child).Text) = (row.Bottom - row.Top, row.Strip.About);
        Canvas.SetTop(_band, row.Top);
        // Without this, the note would still be measured with the text it had before.
        _note.InvalidateMeasure();
        _note.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        // Below the row, or above it near the end of the chart, so that it never covers the strip it is about. It stands on the
        // side of the mouse that has room.
        var (width, height) = (_note.DesiredSize.Width, _note.DesiredSize.Height);
        Canvas.SetLeft(_note, mouse.X + 16 + width <= _canvas.ActualWidth ? mouse.X + 16 : Math.Max(0, mouse.X - 16 - width));
        Canvas.SetTop(_note, row.Bottom + 3 + height <= _canvas.Height ? row.Bottom + 3 : Math.Max(0, row.Top - 3 - height));
        Point(true);
    }

    // The nearest place that is a whole point on the screen. All parts of a block then end on the same line; rounded one by one, the
    // colour behind could show below the one in front.
    private double Whole(double place)
    {
        double scale = System.Windows.Media.VisualTreeHelper.GetDpi(_canvas).DpiScaleY;
        return Math.Round(place * scale) / scale;
    }

    // Shows or hides what follows the mouse.
    private void Point(bool on)
    {
        if (_note == null || _band == null) return;
        _note.Visibility = _band.Visibility = on ? Visibility.Visible : Visibility.Hidden;
    }

    // Adds something at a place, counted from the top left corner of the chart.
    private void Place(UIElement element, double left, double top)
    {
        Canvas.SetLeft(element, left);
        Canvas.SetTop(element, top);
        _canvas.Children.Add(element);
    }
}
