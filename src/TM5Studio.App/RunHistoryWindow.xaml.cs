using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Studio;

public partial class RunHistoryWindow : Window
{
    readonly string folder;
    public RunHistoryWindow(string runsFolder)
    {
        folder = runsFolder;
        InitializeComponent();
        Reload();
    }

    static string ResultLabel(Result result) => result switch
    {
        Result.Passed => "Пройдено",
        Result.Completed => "Завершено",
        Result.Stopped => "Остановлено",
        Result.Fault => "Ошибка TM5",
        Result.Errors => "Ошибки памяти",
        _ => "Нет результата"
    };

    sealed record Row(RunRecord Run)
    {
        public string Heading => Run.Started.LocalDateTime.ToString("g");
        public string Detail => $"{ResultLabel(Run.Result)} · {Run.Profile}";
    }

    void Refresh(object sender, RoutedEventArgs e) => Reload();

    public void Reload()
    {
        var selected = (Runs.SelectedItem as Row)?.Run.Id;
        try
        {
            var rows = RunHistory.Load(folder).Select(run => new Row(run)).ToArray();
            Runs.ItemsSource = rows;
            Runs.SelectedItem = rows.FirstOrDefault(row => row.Run.Id == selected) ?? rows.FirstOrDefault();
            Empty.Text = "Пока нет сохранённых сеансов.\nИстория появится после завершения или остановки теста.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Runs.ItemsSource = null;
            Empty.Text = "Не удалось открыть историю сеансов.";
        }
    }

    void Selected(object sender, SelectionChangedEventArgs e)
    {
        var run = (Runs.SelectedItem as Row)?.Run;
        Empty.Visibility = run == null ? Visibility.Visible : Visibility.Collapsed;
        Detail.Visibility = run == null ? Visibility.Collapsed : Visibility.Visible;
        if (run == null) return;
        Summary.Text = $"{ResultLabel(run.Result)} · {run.Profile}";
        CpuTitle.Text = run.MaxCpuCelsius is double cpu ? $"CPU Package · 0–150 °C · максимум {cpu:F1} °C" : "CPU Package · нет данных датчика";
        RamTitle.Text = run.MaxRamPercent is double ram ? $"ОЗУ системы · 0–100 % · максимум {ram:F1} %" : "ОЗУ системы · нет данных";
        EndTime.Text = TimeSpan.FromSeconds(Math.Clamp(run.DurationSeconds, 0, TimeSpan.FromDays(365).TotalSeconds)).ToString(@"hh\:mm\:ss");
        CpuChart.ShowRun(run);
        RamChart.ShowRun(run);
    }
}
