using System.Windows;
using System.Windows.Media;

namespace Studio;

public class Trend : FrameworkElement
{
    readonly History history = new();
    double now;
    public bool HasData => history.Peak.HasValue;
    public Brush Ink { get; set; } = Brushes.White;
    public double Ceiling {get;set;}=100;
    public bool AutoScale { get; set; }
    public string Update(double time, double? value)
    {
        now = time;
        history.Add(now, value);
        InvalidateVisual();
        return history.Peak?.ToString("N0") ?? "—";
    }
    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight - 5;
        if (width <= 0 || height <= 0) return;
        var max = AutoScale ? Math.Max(1, history.Peak ?? 0) : Ceiling;
        var grid = new Pen(new SolidColorBrush(Color.FromArgb(25, 190, 210, 240)), 1);
        for (int i = 0; i <= 2; i++)
        {
            double y = 2 + height * i / 2;
            dc.DrawLine(grid, new(0, y), new(width, y));
        }
        var pen = new Pen(Ink, 1.8);
        var fill = new LinearGradientBrush(((SolidColorBrush)Ink).Color, Colors.Transparent, 90) { Opacity = .32 };
        Point? previous = null;
        double last = 0;
        foreach (var p in history.Points)
        {
            var point = new Point(width * (1 - (now - p.Time) / History.Seconds), 2 + height * (1 - Math.Clamp(p.Value / max, 0, 1)));
            if (previous is Point a && p.Time - last < 2.5)
            {
                var shape = new StreamGeometry();
                using (var ctx = shape.Open())
                {
                    ctx.BeginFigure(a, true, true);
                    ctx.PolyLineTo([point, new(point.X, height + 2), new(a.X, height + 2)], false, false);
                }
                dc.DrawGeometry(fill, null, shape);
                dc.DrawLine(pen, a, point);
            }
            previous = point;
            last = p.Time;
        }
        if (previous is Point end && now - last < 1.5) dc.DrawEllipse(Ink, null, end, 3, 3);
    }
}
