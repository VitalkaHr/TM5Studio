using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Studio;

public partial class MemCoreWindow
{
    readonly Action fitContent;

    void UpdateStopOptions()
    {
        bool enabled = Awe.IsChecked == true;
        StopPanel.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        int maximum = enabled ? Math.Clamp(Passes.SelectedIndex - 1, 0, 5) : 0;
        int previous = StopAfter.SelectedIndex;
        StopAfter.ItemsSource = new[] { "Выкл." }.Concat(Enumerable.Range(1, maximum).Select(n => n.ToString())).ToArray();
        StopAfter.SelectedIndex = previous > 0 && previous <= maximum ? previous : 0;
        StopAfter.IsEnabled = maximum > 0;
        StopCaption.Text = maximum == 0 ? "Автоостановка доступна от трёх проходов" :
            "Автоостановка · сколько проходов подряд без прироста";
        fitContent();
    }

    void ShowGrowth(PhysicalCoverage? data, int threshold, bool history)
    {
        GrowthBars.Children.Clear();
        GrowthPanel.Visibility = data?.Valid == true ? Visibility.Visible : Visibility.Collapsed;
        fitContent();
        if (data is not { Valid: true }) return;
        int count = data.UniqueByPass.Length;
        int last = data.Gain(count - 1);
        string source = history ? "История AWE" : "AWE";
        GrowthCaption.Text = $"{source} · новые страницы по проходам · первый проход +{data.PagesPerPass:N0}";
        // The first allocation is always entirely new. Scale only subsequent gains.
        int max = Enumerable.Range(1, count - 1).Select(data.Gain).DefaultIfEmpty().Max();
        for (int i = 1; i < count; ++i)
        {
            int gain = data.Gain(i);
            var ink = gain == 0 ? Brushes.Orange : Brushes.Aquamarine;
            var cell = new StackPanel
            {
                Background = Brushes.Transparent, Margin = new Thickness(1, 0, 1, 0),
                ToolTip = $"Проход {i + 1} · новых {gain:N0} · повторных {data.PagesPerPass - gain:N0}\n" +
                    $"Всего уникальных {data.UniqueByPass[i]:N0} · {data.UniqueByPass[i] * (long)data.PageBytes / 1048576.0:F2} МиБ"
            };
            var plot = new Grid { Height = 38 };
            plot.Children.Add(new Border
            {
                VerticalAlignment = VerticalAlignment.Bottom, Background = ink, MaxWidth = 56,
                CornerRadius = new CornerRadius(2), Height = gain == 0 ? 2 : Math.Max(3, 38.0 * gain / max)
            });
            cell.Children.Add(plot);
            cell.Children.Add(new TextBlock
            {
                Text = count <= 6 ? $"{i + 1}  +{gain:N0}" : (i + 1).ToString(),
                TextAlignment = TextAlignment.Center, FontSize = 12, Foreground = ink
            });
            GrowthBars.Children.Add(cell);
        }
        GrowthDetail.Foreground = last == 0 ? Brushes.Orange : Brushes.LightSteelBlue;
        string limit = threshold > 0 ? $" из {threshold}" : "";
        GrowthDetail.Text = $"Проход {count} · новых {last:N0} · повторных {data.PagesPerPass - last:N0} · " +
            $"без прироста подряд {data.ConsecutiveRepeats}{limit}";
    }
}
