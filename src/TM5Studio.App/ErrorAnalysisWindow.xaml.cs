using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Studio;

public partial class ErrorAnalysisWindow : Window
{
    readonly ErrorAnalysis analysis;
    readonly int verified;
    internal ErrorAnalysisWindow(MemCoreEntry item)
    {
        InitializeComponent();
        WindowFit.Attach(this, 530, 650, (w, _) => new Size(530, w < 640 ? 735 : 650));
        analysis = new(item);
        verified = item.Diagnostic?.VerifiedBuffer ?? 0;
        Caption.Text = $"{item.Started.LocalDateTime:dd.MM.yyyy HH:mm:ss}   ·   {item.Title}   ·   {item.Percent}%";
        Report.Text = analysis.Report;
        ShowStats(item);
        Timeline.Text = analysis.Timeline();
        BitSummary.Text = $"Однобитных {analysis.Single}    ·    Многобитных {analysis.Events.Length - analysis.Single}";
        int max = Math.Max(1, Enumerable.Range(0, 64).Max(analysis.Total));
        for (int i = 0; i < 64; ++i)
        {
            var row = new DockPanel { Height = 24 };
            int rise = analysis.Rising[i], fall = analysis.Falling[i];
            row.Children.Add(new TextBlock { Text = i.ToString("00"), Width = 45, Foreground = Brushes.White });
            var counts = new TextBlock { Text = $"{rise} ↑   {fall} ↓   ·   {rise + fall}", Width = 160,
                Margin = new Thickness(0, 0, 12, 0), TextAlignment = TextAlignment.Right, Foreground = Brushes.White };
            DockPanel.SetDock(counts, Dock.Right);
            row.Children.Add(counts);
            var bars = new Grid { Height = 12, Background = new SolidColorBrush(Color.FromRgb(37, 51, 70)) };
            foreach (int weight in new[] { rise, fall, max - rise - fall })
                bars.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weight, GridUnitType.Star) });
            bars.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(103, 225, 191)) });
            var down = new Border { Background = new SolidColorBrush(Color.FromRgb(255, 170, 130)) };
            Grid.SetColumn(down, 1);
            bars.Children.Add(down);
            row.Children.Add(bars);
            Bits.Children.Add(row);
        }
        foreach (var b in analysis.Buffers) Buffers.Items.Add($"Буфер {b.Pass} · {b.MiB} МиБ");
        Buffers.SelectionChanged += (_, _) => DrawMap();
        if (Buffers.Items.Count > 0) Buffers.SelectedIndex = (analysis.Events.FirstOrDefault()?.Buffer ?? 1) - 1;
        else Region.Text = "Нет данных о выделении буфера.";
    }

    void ShowStats(MemCoreEntry item)
    {
        if (item.Selection is not { Valid: true } plan || item.Statistics is not { Length: > 0 and <= 18 } stats ||
            stats.Any(x => x == null) || !stats.Select(x => x.Kind).SequenceEqual(plan.Ids))
        {
            StatsTab.Visibility = Visibility.Collapsed;
            return;
        }
        StatsCaption.Text = $"{plan.Summary}   ·   Начальное число {plan.Seed}";
        Row("Алгоритм", "Время, с", "Сверено, МиБ", "Ошибки", "Первая, с", "Ошибок/ГиБ");
        foreach (var s in stats)
            Row(MemCoreProgress.Plan[s.Kind].Name, s.Seconds > 0 ? $"{s.Seconds:G4}" : "—",
                $"{s.VerifiedBytes / 1048576.0:0.###}", s.Errors.ToString(),
                s.FirstMs is long ms ? $"{ms / 1000.0:F3}" : "—", s.PerGiB ?? "—");

        void Row(params string[] values)
        {
            int row = StatsRows.RowDefinitions.Count;
            StatsRows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i = 0; i < values.Length; ++i)
            {
                var cell = new TextBlock { Text = values[i], Foreground = row == 0 ? Brushes.Aquamarine : Brushes.White,
                    Margin = new Thickness(3, 5, 3, 5), TextWrapping = TextWrapping.Wrap, FontSize = 13,
                    TextAlignment = i == 0 ? TextAlignment.Left : TextAlignment.Right };
                Grid.SetColumn(cell, i);
                Grid.SetRow(cell, row);
                StatsRows.Children.Add(cell);
            }
        }
    }

    void DrawMap()
    {
        if (Buffers.SelectedIndex < 0) return;
        Cells.Children.Clear();
        var buffer = analysis.Buffers[Buffers.SelectedIndex];
        long size = buffer.MiB * 1048576L / ErrorAnalysis.Cells;
        var groups = analysis.Events.Where(x => x.Buffer == buffer.Pass).ToLookup(x => x.Cell);
        int busiest = groups.OrderByDescending(g => g.Count()).FirstOrDefault()?.Key ?? 0;
        Button? selected = null;
        for (int i = 0; i < ErrorAnalysis.Cells; ++i)
        {
            int cell = i;
            var events = groups[cell].ToArray();
            int count = events.Length;
            bool read = buffer.Pass <= verified;
            var color = count switch
            {
                >= 5 => Color.FromRgb(255, 129, 125),
                >= 2 => Color.FromRgb(255, 166, 100),
                1 => Color.FromRgb(255, 216, 113),
                _ => read ? Color.FromRgb(103, 225, 191) : Color.FromRgb(139, 154, 174)
            };
            string label = $"№ {cell + 1}   ·   0x{cell * size:X} – 0x{(cell + 1) * size - 1:X}";
            var button = new Button { Content = !read && count == 0 ? "—" : count.ToString(),
                ToolTip = label, Margin = new Thickness(2), Background = new SolidColorBrush(color),
                BorderThickness = new Thickness(0), Foreground = Brushes.Black };
            void Select()
            {
                if (selected != null) selected.BorderThickness = new Thickness(0);
                selected = button;
                button.BorderBrush = Brushes.White;
                button.BorderThickness = new Thickness(2);
                Region.Text = label + $"\nОшибок {count}   ·   Уникальных смещений {events.Select(e => e.Offset).Distinct().Count()}" +
                    (read ? "" : "\nПолная сверка буфера не подтверждена.") +
                    string.Concat(events.Select(e => $"\n0x{e.Offset:X}   ·   {MemCoreProgress.Plan[e.Algorithm].Name}   ·   XOR 0x{e.Expected ^ e.Actual:X16}"));
                Region.ScrollToHome();
            }
            button.Click += (_, _) => Select();
            Cells.Children.Add(button);
            if (cell == busiest) Select();
        }
    }
}
