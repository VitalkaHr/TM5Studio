using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Studio;

internal sealed record BufferFault(int Pass, int MiB, long Offset)
{
    internal bool Valid => Pass is >= 1 and <= 20 && MiB > 0 && Offset >= 0 &&
        Offset % 8 == 0 && Offset < MiB * 1048576L;
    internal int Cell => (int)(Offset / (MiB * 1048576L / PhysicalCoverage.Cells));

    internal static BufferFault? Parse(string line, int current, int mib)
    {
        if (line.Split(' ') is not ["mismatch", var pass, var kind, var offset, var expected,
            var actual, var thread, var phase] || pass != current.ToString() ||
            !int.TryParse(kind, out int k) || (uint)k >= MemCoreProgress.Plan.Length ||
            !int.TryParse(phase, out int p) || (uint)p >= MemCoreProgress.Plan[k].Phases.Length ||
            !int.TryParse(thread, out int t) || t is < 1 or > 16 ||
            !ulong.TryParse(expected, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var a) ||
            !ulong.TryParse(actual, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b) || a == b ||
            !long.TryParse(offset, out long address)) return null;
        var fault = new BufferFault(current, mib, address);
        return fault.Valid ? fault : null;
    }
}

public partial class MemoryMapWindow : Window
{
    readonly MemCoreEntry entry;
    static readonly Brush fresh = new SolidColorBrush(Color.FromRgb(103, 225, 191));
    static readonly Brush repeated = new SolidColorBrush(Color.FromRgb(113, 185, 255));
    static readonly Brush unknown = new SolidColorBrush(Color.FromRgb(76, 96, 122));
    static readonly Brush error = new SolidColorBrush(Color.FromRgb(255, 129, 125));

    internal MemoryMapWindow(MemCoreEntry item)
    {
        entry = item;
        InitializeComponent();
        WindowFit.Attach(this, 530, 642, (w, _) => new Size(530, w < 660 ? 745 : 642));
        Caption.Text = item.Summary;
        if (item.Fault is { Valid: true } fault)
            Pass.Items.Add($"Проход {fault.Pass} · ошибка");
        else if (item.Coverage is { HasMap: true } data)
        {
            for (int i = 1; i <= data.UniqueByPass.Length; ++i)
                Pass.Items.Add($"Проход {i} из {item.Passes}");
        }
        Pass.SelectedIndex = Pass.Items.Count - 1;
    }

    void SelectPass(object sender, SelectionChangedEventArgs e)
    {
        int index = Pass.SelectedIndex;
        if (index < 0) return;
        Tiles.Children.Clear();
        if (entry.Fault is { Valid: true } fault)
        {
            CoverageBar.Visibility = Visibility.Collapsed;
            Total.Foreground = error;
            Total.Text = $"Несовпадение · смещение {fault.Offset:N0} Б";
            Remaining.Text = "Проход прерван. Для остальных участков результат не подтверждён.";
            Breakdown.Text = $"Буфер {fault.MiB:N0} МиБ · участок {fault.Cell + 1} из {PhysicalCoverage.Cells}";
            End.Text = $"{fault.MiB:N0} МиБ";
            long width = fault.MiB * 1048576L / PhysicalCoverage.Cells;
            for (int i = 0; i < PhysicalCoverage.Cells; ++i)
                AddTile(i, i * width, (i + 1) * width, 0, 0, fault.Cell == i);
            return;
        }

        if (entry.Coverage is not { HasMap: true } c) return;
        int unique = c.UniqueByPass[index];
        long bytes = (long)unique * c.PageBytes;
        double percent = 100.0 * bytes / c.WindowsBytes;
        CoverageBar.Value = percent;
        Total.Text = $"Охвачено {bytes / 1048576.0:N2} МиБ · {percent:F4} % памяти Windows";
        Remaining.Text = $"Вне охвата серии {(c.WindowsBytes - bytes) / 1048576.0:N2} МиБ · уникальных страниц {unique:N0}";
        int gain = c.Gain(index);
        Breakdown.Text = $"Проход {index + 1} · новых страниц {gain:N0} · повторных {c.PagesPerPass - gain:N0}";
        End.Text = $"{(long)c.PagesPerPass * c.PageBytes / 1048576.0:G5} МиБ";
        for (int i = 0; i < PhysicalCoverage.Cells; ++i)
            AddTile(i, (long)c.Boundary(i) * c.PageBytes, (long)c.Boundary(i+1) * c.PageBytes,
                c.NewPages![index][i], c.CellPages(i), false);
    }

    void AddTile(int index, long start, long end, int added, int pages, bool mismatch)
    {
        string label = mismatch ? $"Ошибка по смещению {entry.Fault!.Offset:N0} Б" :
            pages == 0 ? "Нет подтверждённых данных" : $"Новых {added:N0} · повторных {pages - added:N0} · всего страниц {pages:N0}";
        string text = $"Участок {index + 1} · {start:N0}–{end - 1:N0} Б\n{label}";
        var tile = new Border { Margin = new Thickness(2), Background = mismatch ? error : pages == 0 ? unknown : repeated,
            CornerRadius = new CornerRadius(3), ToolTip = text, Focusable = true };
        if (added > 0)
        {
            var split = new Grid();
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(added, GridUnitType.Star) });
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(pages - added, GridUnitType.Star) });
            split.Children.Add(new Border { Background = fresh,
                CornerRadius = added == pages ? tile.CornerRadius : new CornerRadius(3, 0, 0, 3) });
            tile.Child = split;
        }
        if (mismatch) tile.Child = new TextBlock { Text = "×", HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.Black, FontWeight = FontWeights.Bold };
        if (index == 0 || mismatch) Inspector.Text = text;
        tile.MouseEnter += (_, _) => Inspector.Text = text;
        tile.GotFocus += (_, _) => Inspector.Text = text;
        Tiles.Children.Add(tile);
    }
}
