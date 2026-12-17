using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Studio;

public partial class PerformanceWindow : Window
{
    readonly MemCorePerformance result;

    internal PerformanceWindow(MemCoreEntry item, IEnumerable<MemCoreEntry> entries)
    {
        InitializeComponent();
        result = item.Performance!;
        WindowFit.Attach(this, 660, 604 + 29 * Math.Max(0, result.Algorithms.Length - 9) + 18 * (result.Teams?.Length ?? 0));
        Caption.Text = $"{item.Started.LocalDateTime:dd.MM.yyyy HH:mm:ss} · {item.Profile} · {item.Configuration}";
        Total.Text = $"{result.Total:F2} мс  ·  {result.Threads} пот.";
        TeamDetails.Text = result.Teams is { } teams
            ? "Медиана трёх проходов на режим · запись / сверка, МиБ/с\n" +
              string.Join("\n", teams.Select(t =>
                  $"{t.Threads} пот.    {t.Ms:F2} мс    {t.Write:F0} / {t.Verify:F0}" +
                  (t.Threads == result.Threads ? "   ✓ выбор" : "")))
            : $"Среднее за проход · выполнено проходов {item.Passes}";
        var earlier = entries.Where(x => x.Started < item.Started && x.Passes == item.Passes &&
            x.Performance is { } other && result.Comparable(other)).OrderByDescending(x => x.Started).ToArray();
        Baseline.ItemsSource = earlier;
        Baseline.IsEnabled = earlier.Length > 0;
        Baseline.SelectionChanged += (_, _) => RenderRows();
        Baseline.SelectedIndex = earlier.Length == 0 ? -1 : 0;
        RenderRows();
    }

    static string Delta(double current, double previous) => $"{(current / previous - 1) * 100:+0.0;-0.0;0.0} %";

    void RenderRows()
    {
        var before = (Baseline.SelectedItem as MemCoreEntry)?.Performance;
        Difference.Text = before == null ? "Нет более ранних сопоставимых измерений." :
            $"Ранее {before.Total:F2} мс · {before.Threads} пот. · {before.Simd}    Изменение времени {Delta(result.Total, before.Total)}";
        Rows.Children.Clear();
        Rows.RowDefinitions.Clear();
        Row("Алгоритм", "мс", "Запись", "Сверка", "Δ времени");
        for (int i = 0; i < result.Algorithms.Length; ++i)
        {
            var a = result.Algorithms[i];
            Row(MemCoreProgress.Plan[result.Selection?.Ids[i] ?? i].Name, $"{a.TotalMs:F2}", $"{AlgorithmRate.Rate(result.MiB, a.WriteMs):F0}",
                $"{AlgorithmRate.Rate(result.MiB, a.VerifyMs):F0}",
                before == null ? "—" : Delta(a.TotalMs, before.Algorithms[i].TotalMs));
        }
    }

    void Row(params string[] values)
    {
        int row = Rows.RowDefinitions.Count;
        Rows.RowDefinitions.Add(new RowDefinition { Height = new GridLength(29) });
        for (int i = 0; i < values.Length; i++)
        {
            var text = new TextBlock
            {
                Text = values[i], TextAlignment = i == 0 ? TextAlignment.Left : TextAlignment.Right,
                Foreground = row == 0 ? Brushes.LightSteelBlue : Brushes.WhiteSmoke,
                Background = row % 2 == 1 ? new SolidColorBrush(Color.FromRgb(22, 31, 45)) : Brushes.Transparent,
                Padding = new Thickness(5, 3, 5, 3)
            };
            Grid.SetRow(text, row);
            Grid.SetColumn(text, i);
            Rows.Children.Add(text);
        }
    }
}
