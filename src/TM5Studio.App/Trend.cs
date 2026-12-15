using System.Windows;
using System.Windows.Media;

namespace Studio;

public class Trend : FrameworkElement
{
    readonly History history = new();
    readonly Queue<double> errors = new();
    public void ClearErrors() { errors.Clear(); InvalidateVisual(); }
    public void MarkError(double time) => errors.Enqueue(time);
    double now;
    public bool HasData => history.Peak.HasValue;
    static readonly Pen GridPen = FrozenPen(new SolidColorBrush(Color.FromArgb(25, 190, 210, 240)), 1);
    Pen stroke = FrozenPen(Brushes.White, 1.8);
    Brush? fill;

    static Pen FrozenPen(Brush brush, double width)
    {
        var pen = new Pen(brush, width);
        if (pen.CanFreeze) pen.Freeze();
        return pen;
    }

    public Brush Ink
    {
        get => stroke.Brush;
        set
        {
            var brush = value.CloneCurrentValue();
            stroke = FrozenPen(brush, 1.8);
            fill = brush is SolidColorBrush color
                ? new LinearGradientBrush(color.Color, Colors.Transparent, 90) { Opacity = .32 } : null;
            fill?.Freeze();
            InvalidateVisual();
        }
    }
    public double Ceiling {get;set;}=100;
    public bool AutoScale { get; set; }
    public string Update(double time, double? value)
    {
        now = time;
        history.Add(now, value);
        while (errors.TryPeek(out var t) && now - t > History.Seconds) errors.Dequeue();
        InvalidateVisual();
        return history.Peak?.ToString("N0") ?? "—";
    }
    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight - 5;
        if (width <= 0 || height <= 0) return;
        var max = AutoScale ? Math.Max(1, history.Peak ?? 0) : Ceiling;
        for (int i = 0; i <= 2; i++)
        {
            double y = 2 + height * i / 2;
            dc.DrawLine(GridPen, new(0, y), new(width, y));
        }
        var shape = new StreamGeometry();
        Point? previous = null;
        double last = 0;
        using (var ctx = shape.Open())
        {
            foreach (var p in history.Points)
            {
                var point = new Point(width * (1 - (now - p.Time) / History.Seconds),
                    2 + height * (1 - Math.Clamp(p.Value / max, 0, 1)));
                if (previous == null || p.Time - last >= 2.5)
                {
                    if (previous is Point end) ctx.LineTo(new(end.X, height + 2), false, false);
                    ctx.BeginFigure(new(point.X, height + 2), true, false);
                    ctx.LineTo(point, false, false);
                }
                else ctx.LineTo(point, true, false);
                previous = point;
                last = p.Time;
            }
            if (previous is Point final) ctx.LineTo(new(final.X, height + 2), false, false);
        }
        dc.DrawGeometry(fill, stroke, shape);
        foreach (var time in errors)
        {
            double x = width * (1 - (now - time) / History.Seconds);
            dc.DrawRectangle(Brushes.Salmon, null, new Rect(Math.Max(0, x - 1), 2, 2, height));
        }
        if (previous is Point latest && now - last < 1.5) dc.DrawEllipse(Ink, null, latest, 3, 3);
    }
}
