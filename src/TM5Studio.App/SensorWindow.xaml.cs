using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Studio;

public partial class SensorWindow : Window
{
    readonly Dictionary<string, Row> rows = new();
    readonly Stopwatch clock = Stopwatch.StartNew();
    CancellationTokenSource? active;
    public event Action<string>? Package;
    public SensorWindow()
    {
        InitializeComponent();
        Hint.Text = (Sensors.PawnPresent() ? "PawnIO установлен. " : "PawnIO не найден. Часть датчиков может быть недоступна. ") +
            "Для опроса нужны права администратора. Драйверы не устанавливаются.";
        Closed += (_, _) => active?.Cancel();
    }
    public bool Polling => active != null;
    public void StartPolling()
    {
        if (!Polling) Toggle(this, new RoutedEventArgs());
    }
    async void Toggle(object sender, RoutedEventArgs e)
    {
        if (active != null) { active.Cancel(); return; }
        using var cancel = new CancellationTokenSource();
        active = cancel;
        var id = Guid.NewGuid();
        try
        {
            using var pipe = new NamedPipeServerStream(Sensors.Pipe(id), PipeDirection.In, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            var info = new ProcessStartInfo(Environment.ProcessPath!, "--sensors " + id.ToString("N")) { UseShellExecute = true, Verb = "runas" };
            using var process = Process.Start(info)!;
            Connect.Content = "Остановить";
            Hint.Text = "Поиск доступных датчиков…";
            rows.Clear(); Rows.Children.Clear(); clock.Restart();
            cancel.CancelAfter(TimeSpan.FromSeconds(90));
            await pipe.WaitForConnectionAsync(cancel.Token);
            using var input = new StreamReader(pipe);
            while (await input.ReadLineAsync(cancel.Token) is string line)
            {
                cancel.CancelAfter(TimeSpan.FromSeconds(30));
                UpdateRows(JsonSerializer.Deserialize<Reading[]>(line) ?? []);
            }
            Hint.Text = "Процесс опроса завершился.";
        }
        catch (OperationCanceledException) { Hint.Text = "Опрос остановлен или время ожидания истекло."; }
        catch (Exception ex) { Hint.Text = "Опрос недоступен. " + ex.Message; }
        finally
        {
            active = null;
            Connect.Content = "Включить опрос";
            Package?.Invoke("");
            foreach (var row in rows.Values) row.Current.Text = "—";
        }
    }
    public void UpdateRows(Reading[] samples)
    {
        var now = clock.Elapsed.TotalSeconds;
        foreach (var row in rows.Values) row.Current.Text = "—";
        foreach (var sample in samples.OrderBy(x => x.Unit != "°C").ThenBy(x => x.Name != "CPU Package").ThenBy(x => x.Device).ThenBy(x => x.Name))
        {
            if (!rows.TryGetValue(sample.Id, out var row))
            {
                row = new Row(sample);
                rows.Add(sample.Id, row);
                Rows.Children.Add(row.Panel);
            }
            row.Update(sample.Value, now);
        }
        var cpu = samples.FirstOrDefault(x => x.Unit == "°C" && x.Name == "CPU Package");
        Package?.Invoke(cpu == null ? "" : $"  ·  {cpu.Value:F0} °C");
        Hint.Text = $"Датчиков с показаниями: {samples.Length}     •     Обновлено {DateTime.Now:HH:mm:ss}" +
            (cpu == null ? "     •     CPU Package недоступен" : "");
    }

    sealed class Row
    {
        public readonly Border Panel = new() { Background = new SolidColorBrush(Color.FromRgb(21, 29, 41)), CornerRadius = new(8), Padding = new(12, 7, 12, 7), Margin = new(0, 0, 4, 4) };
        readonly Trend? graph;
        readonly string format;
        readonly TextBlock[] fields = Enumerable.Range(0, 4).Select(_ => new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right }).ToArray();
        public TextBlock Current => fields[0];
        double min = double.MaxValue, max = double.MinValue, sum;
        long count;
        public Row(Reading sample)
        {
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
