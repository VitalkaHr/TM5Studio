using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Studio;

public partial class RunHistoryWindow : Window
{
    readonly string folder;
    void OpenCrashes(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!Directory.Exists(CrashLog.Folder))
            {
                MessageBox.Show(this, "Сохранённых отчётов о сбоях пока нет.", "TM5 Studio");
                return;
            }
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(CrashLog.Folder)
                { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, ex.Message, "TM5 Studio");
        }
    }
    public RunHistoryWindow(string runsFolder)
    {
        folder = runsFolder;
        InitializeComponent();
        WindowFit.Attach(this, 760, 530);
        Closed += (_, _) => loading?.Cancel();
        Reload();
    }

    static string ResultLabel(Result result) => result switch
    {
        Result.Passed => "Пройдено",
        Result.Completed => "Завершено",
        Result.Interrupted => "Тест прерван аварийно",
        Result.Stopped => "Остановлено",
        Result.Fault => "Ошибка TM5",
        Result.Errors => "Ошибки памяти",
        _ => "Нет результата"
    };

    sealed record Row(RunRecord Run)
    {
        public string Heading => Run.Started.LocalDateTime.ToString("g") + (Run.ComputerName is string name ? " · " + name : "");
        public string Detail => $"{ResultLabel(Run.Result)} · {Run.Profile}";
    }

    void Refresh(object sender, RoutedEventArgs e) => Reload();

    CancellationTokenSource? loading;
    public Task Loading { get; private set; } = Task.CompletedTask;
    public void Reload()
    {
        loading?.Cancel();
        loading = new CancellationTokenSource();
        Loading = ReloadAsync(loading);
    }

    async Task ReloadAsync(CancellationTokenSource request)
    {
        Empty.Text = "Загрузка истории…";
        var token = request.Token;
        var selected = (Runs.SelectedItem as Row)?.Run.Id;
        try
        {
            var rows = await Task.Run(() => RunHistory.Load(folder, token).Select(run => new Row(run)).ToArray(), token);
            if (token.IsCancellationRequested) return;
            Runs.ItemsSource = rows;
            Runs.SelectedItem = rows.FirstOrDefault(row => row.Run.Id == selected) ?? rows.FirstOrDefault();
            Empty.Text = "Пока нет сохранённых сеансов.\nИстория появится после завершения или остановки теста.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (token.IsCancellationRequested) return;
            Runs.ItemsSource = null;
            Empty.Text = "Не удалось открыть историю сеансов.";
        }
        finally
        {
            if (loading == request) loading = null;
            request.Dispose();
        }
    }

    void Selected(object sender, SelectionChangedEventArgs e)
    {
        var run = (Runs.SelectedItem as Row)?.Run;
        Empty.Visibility = run == null ? Visibility.Visible : Visibility.Collapsed;
        Detail.Visibility = run == null ? Visibility.Collapsed : Visibility.Visible;
        Export.IsEnabled = run != null;
        if (run == null) return;
        Summary.Text = $"{ResultLabel(run.Result)} · {run.Profile}";
        if (run.ComputerName != null) Summary.Text += " · " + run.ComputerName;
        if (run.Setup is { Reason: not GuardStop.None } setup) Summary.Text += " · " + setup.ReasonText;
        if (run.Result == Result.Interrupted) Summary.Text += " · данные до последнего автосохранения";
        CpuTitle.Text = run.MaxCpuCelsius is double cpu ? $"CPU · 0–150 °C · максимум {cpu:F1} °C" : "CPU · нет данных датчика";
        RamTitle.Text = run.MaxRamPercent is double ram ? $"ОЗУ системы · 0–100 % · максимум {ram:F1} %" : "ОЗУ системы · нет данных";
        EndTime.Text = TimeSpan.FromSeconds(Math.Clamp(run.DurationSeconds, 0, TimeSpan.FromDays(365).TotalSeconds)).ToString(@"hh\:mm\:ss");
        CpuChart.ShowRun(run);
        RamChart.ShowRun(run);
        Counts.Text = DiagnosticReport.Counts(run.Diagnostics);
        SourcePicker.IsEnabled = run.Diagnostics != null;
        SourcePicker.SelectedIndex = run.Diagnostics is { Window.Length: 0, Journal.Length: > 0 } ? 1 : 0;
        UpdateDiagnostics(run);
    }

    void SourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Runs.SelectedItem is Row row) UpdateDiagnostics(row.Run);
    }

    void UpdateDiagnostics(RunRecord run)
    {
        bool log = SourcePicker.SelectedIndex == 1;
        var trace = run.Diagnostics;
        ErrorEvent[] events = trace == null ? [] : log ? trace.Journal : trace.Window;
        CpuChart.ShowErrors(events);
        CpuChart.ToolTip = "Красные линии — время обнаружения по выбранному источнику.";
        Statistics.Text = trace == null ? "" : DiagnosticReport.Statistics(trace, log);
        Events.ItemsSource = events.Select(item => DiagnosticReport.Line(item, log)).ToArray();
        Events.ToolTip = log ? "Время Studio и время из строки журнала TM5. Прочерк означает отсутствие данных." :
            "Время обнаружения и прирост счётчика. Цикл и шаг при опросе. Номер теста оценён по профилю.";
    }

    async void ExportReport(object sender, RoutedEventArgs e)
    {
        if (Runs.SelectedItem is not Row row) return;
        var run = row.Run;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Текстовый отчёт (*.txt)|*.txt", DefaultExt = ".txt",
            FileName = $"TM5Studio-{run.Started.LocalDateTime:yyyyMMdd-HHmmss}.txt",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return;
        var path = dialog.FileName;
        try
        {
            await Task.Run(() => DiagnosticReport.Save(path, run, ResultLabel(run.Result)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (IsVisible) MessageBox.Show(this, "Не удалось записать отчёт. " + ex.Message, "TM5 Studio");
        }
    }
}
