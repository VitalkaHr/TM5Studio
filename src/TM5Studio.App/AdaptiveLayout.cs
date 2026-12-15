using System.Windows;
using System.Windows.Controls;

namespace Studio;

public partial class MainWindow
{
    Size Adapt(double width, double height)
    {
        bool icons = width < 970 || height < 510;
        double rail = icons ? 53 : 170;
        NavigationWidth.Width = new GridLength(rail);
        Rail.Margin = icons ? new Thickness(7, 7, 7, 7) : new Thickness(9, 18, 9, 18);
        Navigation.Tag = icons ? "icons" : "full";
        foreach (Button button in Navigation.Children)
            button.Height = height < 390 ? 34 : 40;
        Product.Visibility = VersionTag.Visibility = icons ? Visibility.Collapsed : Visibility.Visible;
        Logo.ToolTip = "TM5 Studio " + VersionTag.Text;
        width -= rail;
        bool stacked = width < 665;
        Passport.ColumnDefinitions[0].Width = new GridLength(stacked ? 1 : 1.36, GridUnitType.Star);
        Passport.ColumnDefinitions[1].Width = stacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetRow(MemoryPanel, stacked ? 1 : 0);
        Grid.SetColumn(MemoryPanel, stacked ? 0 : 1);
        ComputerCard.Margin = stacked ? new Thickness(0, 0, 0, 10) : new Thickness(0, 0, 12, 0);
        ModuleSummary.Visibility = height >= 665 || stacked ? Visibility.Visible : Visibility.Collapsed;
        bool compact = height < 700 || width < 810;
        bool tiny = height < 400 && !stacked;
        bool medium = compact && width >= 810 && height >= 560;
        bool shortView = height < 520 || stacked;
        Page.Padding = tiny ? new Thickness(6, 3, 6, 3) : medium ? new Thickness(18,12,18,12) : compact ? new Thickness(10, 7, 10, 7) : new Thickness(18, 20, 18, 20);
        Header.Margin = new Thickness(0, 0, 0, tiny ? 3 : compact ? 7 : 18);
        Brand.FontSize = compact ? 18 : 23;
        Brand.Visibility = width < 525 && Overview.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        FolderButton.Content = compact ? "Папка TM5" : "Выбрать папку TM5";
        foreach (var b in Header.Children.OfType<Button>())
        {
            b.Padding = compact ? new Thickness(9, 5, 9, 5) : new Thickness(15, 8, 15, 8);
            b.Margin = new Thickness(compact ? 4 : 10, 0, 0, 0);
        }

        RamCaption.Text = tiny ? "ОЗУ" : "ОЗУ системы";
        CpuCaption.Text = tiny ? "CPU" : "Процессор";
        Metrics.Margin = new Thickness(0, 0, 0, tiny ? 3 : compact ? 6 : 16);
        for (int i = 0; i < 4; i++)
        {
            var card = (Border)Metrics.Children[i];
            Grid.SetRow(card, stacked ? i / 2 : 0);
            Grid.SetColumn(card, stacked ? i % 2 : i);
            Metrics.ColumnDefinitions[i].Width = stacked && i >= 2 ? new GridLength(0) :
                new GridLength(i == 1 ? 1.22 : 1, GridUnitType.Star);
            var stack = (StackPanel)card.Child;
            stack.Orientation = tiny ? Orientation.Horizontal : Orientation.Vertical;
            var caption = (DockPanel)stack.Children[0];
            caption.Margin = new Thickness(0, 0, tiny ? 6 : 0, 0);
            caption.VerticalAlignment = VerticalAlignment.Center;
            card.Padding = tiny ? new Thickness(5, 1, 5, 1) : medium ? new Thickness(12, 8, 12, 8) : compact ? new Thickness(8, 4, 8, 4) : new Thickness(12, 12, 12, 12);
            card.Margin = new Thickness(3, 0, 3, stacked ? 4 : 0);
        }
        foreach (var value in new[] { CpuValue, RamValue, TempValue, PagesValue })
            value.FontSize = tiny ? 13 : medium ? 20 : compact ? 16 : 23;
        foreach (var detail in new[] { CpuDetail, RamDetail, TempDetail, PagesDetail })
            detail.Visibility = compact && !medium ? Visibility.Collapsed : Visibility.Visible;
        foreach (var peak in new[] { CpuPeak, RamPeak, TempPeak, PagesPeak })
            peak.Visibility = tiny || width < 810 && !stacked || width < 460 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var trend in new[] { CpuGraph, RamGraph, TempGraph, PagesGraph })
        {
            trend.Visibility = tiny ? Visibility.Collapsed : Visibility.Visible;
            trend.Height = shortView ? 17 : compact ? 31 : 46;
        }

        Body.ColumnDefinitions[0].Width = stacked ? new GridLength(1, GridUnitType.Star) : new GridLength(medium ? 312 : compact ? 274 : 317);
        Body.ColumnDefinitions[1].Width = stacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Body.RowDefinitions[0].Height = stacked ? new GridLength(291) : new GridLength(1, GridUnitType.Star);
        Body.RowDefinitions[1].Height = stacked ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetRow(SessionCard, stacked ? 1 : 0);
        Grid.SetColumn(SessionCard, stacked ? 0 : 1);
        OptionsCard.Margin = stacked ? new Thickness(0, 0, 0, 6) : new Thickness(0, 0, compact ? 8 : 16, 0);
        OptionsCard.Padding = SessionCard.Padding = tiny ? new Thickness(8, 4, 8, 4) : medium ? new Thickness(16, 12, 16, 12) : compact ? new Thickness(10, 7, 10, 7) : new Thickness(16, 18, 16, 18);
        OptionsTitle.Visibility = shortView ? Visibility.Collapsed : Visibility.Visible;
        OptionsTitle.Margin = new Thickness(0, 0, 0, compact ? 4 : 10);
        foreach (var combo in new[] { Profile, Mode, Duration })
        {
            combo.Height = tiny ? 24 : shortView ? 26 : medium ? 35 : compact ? 31 : 39;
            combo.Margin = new Thickness(0, compact ? 1 : 5, 0, tiny ? 3 : compact ? 5 : 12);
        }
        Action.Height = medium ? 39 : compact ? 33 : 44;
        LogHeader.Margin = compact ? new Thickness(0, 3, 0, 3) : new Thickness(0, 12, 0, 10);
        SequencePanel.Height = shortView ? 38 : 48;
        Footer.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        if (Overview.Visibility == Visibility.Visible)
            return new Size(410 + rail, stacked ? 420 : 330);
        return stacked ? new Size(410 + rail, 825) : new Size(645 + rail, tiny ? 335 : shortView ? 398 : compact ? 478 : 700);
    }
}
