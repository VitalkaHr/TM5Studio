using System.Windows;
using System.Windows.Media;

namespace Studio;

public sealed class RunChart : FrameworkElement
{
    IReadOnlyList<RunPoint> samples = [];
    IReadOnlyList<ErrorEvent> markers = [];
    public void ShowErrors(IReadOnlyList<ErrorEvent> events)
    {
        markers = events;
        InvalidateVisual();
    }
    double duration = 1, interval = 1;
    public bool Temperature { get; set; }
    public Brush Ink { get; set; } = Brushes.White;

    public void ShowRun(RunRecord? run)
    {
        markers = [];
        samples = run?.Samples ?? [];
        duration = Math.Max(1, run?.DurationSeconds ?? 0);
        interval = run?.SampleIntervalSeconds ?? 1;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth - 8, height = ActualHeight - 8;
        if (width <= 0 || height <= 0) return;
        var grid = new Pen(new SolidColorBrush(Color.FromArgb(42, 190, 210, 240)), 1);
        for (int i = 0; i <= 4; i++)
        {
            double y = 4 + height * i / 4;
            dc.DrawLine(grid, new(4, y), new(4 + width, y));
            double x = 4 + width * i / 4;
            dc.DrawLine(grid, new(x, 4), new(x, 4 + height));
        }
        var pen = new Pen(Ink, 2);
        Point? previous = null;
        double last = 0;
        var series = new StreamGeometry();
        using (var ctx = series.Open())
        {
            foreach (var sample in samples)
            {
                double? value = Temperature ? sample.CpuCelsius : sample.RamPercent;
                if (value is not double v) { previous = null; continue; }
                var point = new Point(4 + width * Math.Clamp(sample.Second / duration, 0, 1),
                    4 + height * (1 - Math.Clamp(v / (Temperature ? 150 : 100), 0, 1)));
                if (previous != null && sample.Second - last <= interval * 1.8)
                    ctx.LineTo(point, true, false);
                else
                {
                    ctx.BeginFigure(point, false, false);
                    dc.DrawEllipse(Ink, null, point, 1.8, 1.8);
                }
                previous = point;
                last = sample.Second;
            }
        }
        dc.DrawGeometry(null, pen, series);
        foreach (var e in markers)
        {
            var x = 4 + width * Math.Clamp(e.Second / duration, 0, 1);
            dc.DrawRectangle(Brushes.Salmon, null, new Rect(x - 1, 4, 2, height));
        }
    }
}
