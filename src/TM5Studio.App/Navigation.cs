using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Studio;

public partial class MainWindow
{
    readonly ComputerProfile computer;
    static readonly Brush SelectedNav = new SolidColorBrush(Color.FromRgb(25, 59, 57));

    void OpenOverview(object sender, RoutedEventArgs e) => Navigate(true);
    void OpenTesting(object sender, RoutedEventArgs e) => Navigate(false);
    void StopFromOverview(object sender, RoutedEventArgs e)
    {
        if (!vm.Idle && !stopping) RequestStop();
    }

    void Navigate(bool home)
    {
        Overview.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        Body.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
        Brand.Text = home ? "Обзор" : "Тестирование";
        foreach (var button in new[] { HomeNav, TestNav })
        {
            bool selected = (button == HomeNav) == home;
            button.Background = selected ? SelectedNav : Brushes.Transparent;
            button.Foreground = selected ? (Brush)Resources["mint"] : Brushes.LightSteelBlue;
        }
        UpdateNavigation();
        if (Content is ScrollViewer scroll)
        {
            scroll.ScrollToTop();
            refreshLayout();
        }
    }

    void UpdateNavigation()
    {
        bool home = Overview.Visibility == Visibility.Visible;
        GoTest.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        TopState.Visibility = GoTest.Visibility;
        GoTest.Content = vm.Idle ? "К тестированию  →" : "Сеанс  " + vm.Elapsed;
        FolderButton.Visibility = vm.Idle ? Visibility.Visible : Visibility.Collapsed;
        HomeStop.Visibility = home && !vm.Idle ? Visibility.Visible : Visibility.Collapsed;
        HomeStop.IsEnabled = !stopping && Action.IsEnabled;
        OverviewPlan.Text = vm.Idle ? $"{Duration.SelectedItem} · {Mode.SelectedItem}" :
            $"{Status.Text} · {vm.Elapsed} · ошибок {ErrorValue.Text}";
    }

    void EditName(object sender, RoutedEventArgs e)
    {
        if (!NameEditor.IsVisible)
        {
            ComputerTitle.Visibility = Visibility.Collapsed;
            NameEditor.Visibility = Visibility.Visible;
            NameEditor.Text = ComputerTitle.Text;
            Rename.Content = "Сохранить";
            NameEditor.Focus();
            NameEditor.SelectAll();
            return;
        }
        try
        {
            computer.Save(NameEditor.Text);
            ComputerTitle.Text = NameEditor.Text.Trim();
            CloseEditor();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            MessageBox.Show(this, "Не удалось сохранить имя. " + ex.Message, "TM5 Studio");
        }
    }

    void NameKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) EditName(sender, e);
        else if (e.Key == Key.Escape) CloseEditor();
        else return;
        e.Handled = true;
    }

    void CloseEditor()
    {
        NameEditor.Visibility = Visibility.Collapsed;
        ComputerTitle.Visibility = Visibility.Visible;
        Rename.Content = "Изменить";
    }
}
