using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Studio;

public partial class SensorWindow : Window
{
    readonly Dictionary<string, Row> rows = new();
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly SensorMonitor monitor;
    public event Action<double?>? Package;
    public SensorWindow() : this(new SensorMonitor()) { Closed += (_, _) => monitor.Stop(); }
    public SensorWindow(SensorMonitor monitor)
    {
        this.monitor = monitor;
        InitializeComponent();
        WindowFit.Attach(this, 685, 355);
        Hint.Text = (Sensors.PawnPresent() ? "PawnIO установлен. " : "PawnIO не найден. Часть датчиков может быть недоступна. ") +
            "Для опроса нужны права администратора. Драйверы не устанавливаются.";
        monitor.Changed += RefreshMonitor;
        Closed += (_, _) => monitor.Changed -= RefreshMonitor;
        if (Polling || monitor.Status.Length > 0) RefreshMonitor();
    }
    public bool Polling => monitor.Polling;
    public void StartPolling()
    {
        if (!Polling) _ = monitor.ToggleAsync();
    }
    async void Toggle(object sender, RoutedEventArgs e) => await monitor.ToggleAsync();
    void RefreshMonitor()
    {
        Connect.Content = Polling ? "Остановить" : "Включить опрос";
        if (Polling && monitor.Status.Length > 0)
        {
            rows.Clear();
            Rows.Children.Clear();
            clock.Restart();
        }
        UpdateRows(monitor.Latest);
        if (monitor.Status.Length > 0) Hint.Text = monitor.Status;
    }
    public void UpdateRows(Reading[] samples)
    {
        var now = clock.Elapsed.TotalSeconds;
        foreach (var row in rows.Values) row.Current.Text = "—";
        var cpu = Sensors.CpuTemperature(samples);
        foreach (var sample in samples)
        {
            if (!rows.TryGetValue(sample.Id, out var row))
            {
                row = new Row(sample);
                rows.Add(sample.Id, row);
                int index = rows.Values.Count(other => other.Order.CompareTo(row.Order) < 0);
                Rows.Children.Insert(index, row.Panel);
            }
            row.Update(sample.Value, now);
        }
        Package?.Invoke(cpu?.Value);
        Hint.Text = $"Датчиков с показаниями: {samples.Length}     •     Обновлено {DateTime.Now:HH:mm:ss}" +
            (cpu == null ? "     •     Температура CPU недоступна" : "");
    }

    sealed class Row
    {
        public readonly Border Panel = new() { Background = new SolidColorBrush(Color.FromRgb(21, 29, 41)), CornerRadius = new(8), Padding = new(12, 7, 12, 7), Margin = new(0, 0, 4, 4) };
        public readonly (bool OtherUnit, bool OtherSensor, string Device, string Name, string Id) Order;
        readonly Trend? graph;
        readonly string format;
        readonly TextBlock[] fields = Enumerable.Range(0, 4).Select(_ => new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right }).ToArray();
        public TextBlock Current => fields[0];
        double min = double.MaxValue, max = double.MinValue, sum;
        long count;
        public Row(Reading sample)
        {
            Order = (sample.Unit != "°C", Sensors.CpuTemperature([sample]) == null, sample.Device, sample.Name, sample.Id);
            format = sample.Unit == "В" ? "F3" : sample.Unit == "Вт" ? "F2" : "F1";
            var grid = new Grid();
            Panel.Child = grid;
            foreach (double size in new[] { 2.5, 1.25, 1, 1, 1, 1 }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new(size, GridUnitType.Star) });
            var names = new StackPanel();
            names.Children.Add(new TextBlock { Text = sample.Name + " · " + sample.Unit, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = sample.Name });
            names.Children.Add(new TextBlock { Text = sample.Device, FontSize = 12, Foreground = Brushes.LightSteelBlue, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = sample.Device });
            grid.Children.Add(names);
            if (sample.Unit == "°C")
            {
                graph = new Trend { Ink = Brushes.Aquamarine, Height = 32, Margin = new(6, 0, 6, 0), ToolTip = "Шкала 0–120 °C", Ceiling = 120 };
                Grid.SetColumn(graph, 1); grid.Children.Add(graph);
            }
            Current.Foreground = Brushes.Aquamarine;
            for (int i = 0; i < 4; i++) { Grid.SetColumn(fields[i], i + 2); grid.Children.Add(fields[i]); }
        }
        public void Update(double value, double now)
        {
            min = Math.Min(min, value); max = Math.Max(max, value); sum += value; count++;
            Current.Text = value.ToString(format);
            fields[1].Text = min.ToString(format);
            fields[2].Text = (sum / count).ToString(format);
            fields[3].Text = max.ToString(format);
            graph?.Update(now, value);
        }
    }
}
