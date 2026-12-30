// ON TRIAL (30 December 2026): a thin ring around each pie of the process list, only there while the list is filtered. It marks
// how much of the whole PC the listed programs use together, on the same scale as the pie.
//
// Everything about the rings has "PieRing" in its line. To remove them: delete this file, and then every line with "PieRing" in
// MainWindow.xaml, MainWindow.xaml.cs and Theme.cs. The style "InfoButton" in MainWindow.xaml is then not used any more.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using VitalSignsStrip.Core;

namespace VitalSignsStrip;

// One ring. It takes no room of its own and draws a little outside the pie it lies on.
public sealed class PieRing : FrameworkElement
{
    // The words about the ring at the end of its pie's tooltip, smaller and paler, because they are only an addition.
    private readonly TextBlock _note = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 0), Opacity = 0.8, Visibility = Visibility.Collapsed };

    // The tooltip of the pie: its own text, and below it the note.
    public FrameworkElement TipWith(string text)
    {
        // There is one note, which moves from the earlier tooltip to the new one.
        if (_note.Parent is Panel earlier) earlier.Children.Remove(_note);
        _note.SetResourceReference(TextBlock.FontSizeProperty, "SizePieRingNote");
        _note.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        return new StackPanel { MaxWidth = 460, Children = { new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, _note } };
    }

    // Tells in the note what the table is filtered to and what the ring then shows. Without a ring there is no note.
    // "what" is the name of the pie, such as "CPU".
    public void Explain(string filter, string what)
    {
        _note.Text = $"{filter} The thin ring here shows how much of the {what} they use together.";
        _note.Visibility = _percent > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // The pie has a radius of 36 (MainWindow.xaml), so 4 stay empty between the two.
    private const double Radius = 41, Thickness = 1;

    // The colour, given in the layout file, so that it follows the dark or light theme.
    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(nameof(Stroke), typeof(Brush), typeof(PieRing),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public Brush? Stroke { get => (Brush?)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }

    // How much of the full circle is drawn, clockwise from the top. It is only drawn again after a change that can be seen.
    private double _percent;
    public double Percent
    {
        get => _percent;
        set
        {
            value = Math.Round(Math.Clamp(value, 0, 100), 1);
            if (value == _percent) return;
            _percent = value;
            InvalidateVisual();
        }
    }

    // Draws the ring around the middle of the pie.
    protected override void OnRender(DrawingContext drawing)
    {
        if (_percent <= 0) return;
        var centre = new Point(ActualWidth / 2, ActualHeight / 2);
        var pen = new Pen(Stroke, Thickness);
        // A full circle can't be drawn as an arc, because it would start and end at the same point.
        if (_percent >= 100)
        {
            drawing.DrawEllipse(null, pen, centre, Radius, Radius);
            return;
        }
        double angle = _percent / 50 * Math.PI;
        var end = new Point(centre.X + Radius * Math.Sin(angle), centre.Y - Radius * Math.Cos(angle));
        var arc = new ArcSegment(end, new(Radius, Radius), 0, _percent > 50, SweepDirection.Clockwise, true);
        drawing.DrawGeometry(null, pen, new PathGeometry([new PathFigure(new(centre.X, centre.Y - Radius), [arc], false)]));
    }
}

// The part of the window that sets the rings and explains them.
public partial class MainWindow
{
    // Sets all four from the total of the filtered table, or hides them if there is none, because the whole list only repeats
    // the pies. A ring never gets longer than the slice, because a part can't be more than the whole: programs share graphics
    // memory, so their sum can be too high.
    private void ShowPieRings(ProcessTotal? total)
    {
        static double Part(double? listed, int? whole) => whole is > 0 ? Math.Min(listed ?? 0, whole.Value) : 0;
        CpuPieRing.Percent = Part(total?.Cpu, _totalCpu);
        MemoryPieRing.Percent = Part(total?.Memory * 100.0 / PcMemory, _totalMemory);
        GpuPieRing.Percent = Part(total?.Gpu, GpuPercent);
        GpuMemoryPieRing.Percent = Part(total?.GpuMemory * 100.0 / _totalGpu?.MemoryTotal, _totalGpu?.MemoryPercent);
        ShowPieRingInfo();
    }

    // The four pies with their rings and names.
    private (FrameworkElement Pie, PieRing Ring, string Name)[] PieRings =>
        [(CpuPie, CpuPieRing, "CPU"), (MemoryPie, MemoryPieRing, "RAM"), (GpuPie, GpuPieRing, "GPU"), (GpuMemoryPie, GpuMemoryPieRing, "GPU RAM")];

    // Explains the rings: at the end of each pie's tooltip, and at the icon beside "TOTAL". Both first say what the table is
    // filtered to at the moment. The icon is only there while at least one ring can be seen: not in a narrow window, which has
    // no pies.
    private void ShowPieRingInfo()
    {
        string filter = $"The table is currently filtered{(Sought.Length > 0 ? " by your search" : "")} to show only {Narrowed()}.";
        foreach (var (_, ring, name) in PieRings) ring.Explain(filter, name);

        // The window can be too narrow for the pies of the graphics processor, or for all of them.
        var shown = PieRings.Where(one => _charts && (one.Ring != GpuPieRing || _gpuCharts) && (one.Ring != GpuMemoryPieRing || _gpuMemoryCharts)).ToList();
        bool seen = shown.Any(one => one.Ring.Percent > 0);
        PieRingInfo.Visibility = seen ? Visibility.Visible : Visibility.Collapsed;
        if (!seen) return;
        // Names only the pies that are there, such as "CPU, RAM and GPU".
        string names = string.Join(", ", shown.SkipLast(1).Select(one => one.Name)) + " and " + shown[^1].Name;
        string text = $"{filter} The thin ring around each pie shows how much of the {names} they use together. The pies themselves still show the whole PC.";
        PieRingInfo.ToolTip = text;
        AutomationProperties.SetHelpText(PieRingInfo, text);
    }

    // Adds the notes about the rings to the tooltips of the pies, once these have their own texts.
    private void AddPieRingNotes()
    {
        foreach (var (pie, ring, _) in PieRings)
            if (pie.ToolTip is string text) pie.ToolTip = ring.TipWith(text);
        ShowPieRingInfo();
    }
}
