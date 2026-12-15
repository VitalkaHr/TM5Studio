using System.Windows;
using System.Windows.Media;

namespace Studio;

internal readonly record struct RatePoint(long Ms, ulong Write, ulong Read);
internal readonly record struct HeatPoint(long Ms, double? Cpu);

public sealed class MemCorePlot : FrameworkElement
{
    IReadOnlyList<RatePoint> rates = [];
    IReadOnlyList<HeatPoint> temperatures = [];
    long duration;

    internal void Update(IReadOnlyList<RatePoint> speeds, IReadOnlyList<HeatPoint> heat, long elapsed)
    {
        rates = speeds;
        temperatures = heat;
        duration = Math.Max(1, elapsed);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth - 8, h = ActualHeight - 8;
        if (w <= 0 || h <= 0) return;
        var grid = new Pen(new SolidColorBrush(Color.FromArgb(45, 181, 202, 235)), 1);
        for (int i = 0; i <= 4; i++)
        {
            double y = 4 + h * i / 4;
            dc.DrawLine(grid, new(4, y), new(w + 4, y));
        }
        void Draw(IEnumerable<(long Ms, double? Value)> points, double maximum, Brush ink)
        {
            Point? previous = null;
            var pen = new Pen(ink, 1.6);
            foreach (var (time, value) in points)
            {
                if (value is not double v) { previous = null; continue; }
                var point = new Point(4 + w * Math.Clamp((double)time / duration, 0, 1),
                    4 + h * (1 - Math.Clamp(v / maximum, 0, 1)));
                if (previous is Point from) dc.DrawLine(pen, from, point);
                dc.DrawEllipse(ink, null, point, 1.8, 1.8);
                previous = point;
            }
        }
        if (rates.Count > 0)
        {
            double max = Math.Max(1, rates.Max(x => Math.Max(x.Write, x.Read)));
            Draw(rates.Select(x => (x.Ms, (double?)x.Write)), max, Brushes.Aquamarine);
            Draw(rates.Select(x => (x.Ms, (double?)x.Read)), max, Brushes.DeepSkyBlue);
        }
        Draw(temperatures.Select(x => (x.Ms, x.Cpu)), 150, Brushes.Orange);
    }
}
