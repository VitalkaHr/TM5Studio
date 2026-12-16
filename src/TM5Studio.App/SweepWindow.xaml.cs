using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Studio;

public partial class SweepWindow : Window
{
    static readonly int[] Limits = [1, 8, 64, 256];
    readonly string folder;
    Process? worker;
    bool closePending, stopping;
    SweepResult? displayed;
    RamTimings? pending;

    void ImportClick(object sender, RoutedEventArgs e)
    {
        if (pending == null)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "CPU-Z TXT|*.txt" };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                pending = RamTimings.Read(dialog.FileName);
                if (pending == null) { Status.Text = "В разделе Chipset не найдены все четыре тайминга."; return; }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Status.Text = "Не удалось прочитать отчёт CPU-Z.";
                return;
            }
        }
        else pending = null;
        UpdateTimingLabel();
    }

    void UpdateTimingLabel()
    {
        TimingLabel.Text = pending == null ? "Новый замер · тайминги не указаны"
            : $"Следующий замер · CPU-Z TXT · {pending} (CL-tRCD-tRP-tRAS)";
        Import.Content = pending == null ? "Тайминги из CPU-Z…" : "Убрать тайминги";
    }

    void ExportClick(object sender, RoutedEventArgs e)
    {
        if (worker != null || displayed is not { Valid: true } result) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "CSV|*.csv",
            FileName = $"MemCore-{result.Started:yyyyMMdd-HHmmss}-{result.Threads}T.csv" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            SweepReport.Export(result, dialog.FileName);
            Status.Text = "Отчёт CSV сохранён. " + Quality(result);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status.Text = "Не удалось сохранить CSV. Проверьте доступ к файлу.";
        }
    }

    static string Quality(SweepResult result)
    {
        if (result.Points[0].Diagnostics == null)
            return $"Медиана из {result.Repeats} · точек с разбросом >20 % — {result.Points.Count(p => p.Noise != 0)} из {result.Points.Length}";
        int Count(string grade) => result.Points.Count(p => p.Quality(result.Pinned) == grade);
        var peak = result.Points.Max(p => p.Diagnostics?.BackgroundPermille);
        string cpu = peak is int bg ? $"до {bg / 10.0:F1} %" : "нет данных";
        return $"Оценка точек · высокая {Count("Высокая")} · средняя {Count("Средняя")} · низкая {Count("Низкая")}   |   Фон ЦП {cpu}";
    }

    internal SweepWindow(string directory)
    {
        folder = directory;
        InitializeComponent();
        WindowFit.Attach(this, 610, 600);
        SizeChanged += (_, _) =>
        {
            DelayGraph.Height = SpeedGraph.Height = ActualHeight < 680 ? 46 : 85;
            Graphs.Visibility = ActualHeight < 480 ? Visibility.Collapsed : Visibility.Visible;
        };
        Threads.ItemsSource = Enumerable.Range(1, Math.Min(16, Environment.ProcessorCount));
        Threads.SelectedIndex = 0;
        Limit.ItemsSource = Limits.Select(x => $"{x} МиБ");
        Limit.SelectionChanged += (_, _) =>
        {
            if (Limit.SelectedIndex >= 0)
                Budget.Text = $"Задержка в один поток · 5 повторов · до {2 * Limits[Limit.SelectedIndex]} МиБ под буферы";
        };
        Limit.SelectedIndex = 2;
        History.SelectionChanged += (_, _) =>
        {
            if (History.SelectedItem is SweepResult result)
            {
                Render(result);
                Export.IsEnabled = true;
                Status.Text = Quality(result);
            }
        };
        DelayGraph.SizeChanged += (_, _) => Draw();
        SpeedGraph.SizeChanged += (_, _) => Draw();
        Closing += (_, e) =>
        {
            if (worker == null) return;
            e.Cancel = closePending = true;
            Stop();
        };
        Status.Text = "Нажмите «Измерить» для запуска. По возможности закройте фоновые задачи.";
        Caches.Text = "Размеры кэшей будут определены при запуске.";
        try
        {
            History.ItemsSource = SweepResult.Recent(folder).ToList();
            if (History.Items.Count > 0) History.SelectedIndex = 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status.Text = "История недоступна. Можно запустить новое измерение.";
        }
    }

    void Render(SweepResult result)
    {
        displayed = result;
        string Cache(int value) => value > 0 ? SweepPoint.Size(value) : "—";
        Caches.Text = $"L1 данных   {Cache(result.L1)}     L2   {Cache(result.L2)}     L3   {Cache(result.L3)}     ·     " +
            (result.Pinned ? "С привязкой" : "Без привязки") +
            $" · чтение, запись, копирование — {result.Threads} пот." +
            (result.Timings == null ? "" : $" · CPU-Z TXT {result.Timings}");
        Progress.Value = 100.0 * result.Points.Length / SweepResult.Count(result.Limit);
        Rows.Children.Clear();
        foreach (var p in result.Points)
        {
            var row = new System.Windows.Controls.Primitives.UniformGrid
            {
                Columns = 6, Height = 23, ToolTip = p.Details(result.Pinned),
                Background = Rows.Children.Count % 2 == 0 ? new SolidColorBrush(Color.FromRgb(22, 31, 45)) : Brushes.Transparent
            };
            foreach (var value in new[] { SweepPoint.Size(p.KiB), $"{p.Ns:F2}", $"{p.Read:N0}", $"{p.Write:N0}", $"{p.Copy:N0}" })
                row.Children.Add(new TextBlock
                {
                    Text = value + (((p.Noise << 1) & (1 << row.Children.Count)) != 0 ? " *" : ""),
                    TextAlignment = row.Children.Count == 0 ? TextAlignment.Left : TextAlignment.Right,
                    Foreground = row.Children.Count == 1 ? Brushes.Orange : Brushes.WhiteSmoke,
                    VerticalAlignment = VerticalAlignment.Center
                });
            string grade = p.Quality(result.Pinned);
            row.Children.Add(new TextBlock
            {
                Text = grade, FontSize = 13, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
                Foreground = grade switch { "Высокая" => Brushes.Aquamarine, "Средняя" => Brushes.Khaki,
                    "Низкая" => Brushes.LightSalmon, _ => Brushes.LightGray }
            });
            Rows.Children.Add(row);
        }
        Draw();
    }

    void Draw()
    {
        var item = displayed;
        if (item == null) return;
        DelayGraph.Children.Clear();
        SpeedGraph.Children.Clear();
        var points = item.Points;
        int count = SweepResult.Count(item.Limit);
        double delay = points.Length > 0 ? Math.Ceiling(points.Max(p => p.Ns)) : 1;
        double speed = points.Length > 0 ? Math.Ceiling(points.Max(p => Math.Max(p.Read, Math.Max(p.Write, p.Copy)))) : 1;
        string span = $"4 КиБ → {item.Limit} МиБ";
        DelayScale.Text = $"0–{delay:N0} нс   ·   {span}";
        SpeedScale.Text = $"0–{speed:N0} МиБ/с   ·   {span}";
        foreach (var canvas in new[] { DelayGraph, SpeedGraph })
        {
            double w = canvas.ActualWidth - 10, h = canvas.ActualHeight - 10;
            if (w <= 0 || h <= 0) continue;
            double X(double n) => 5 + w * n / (count - 1);
            for (int i = 0; i <= 4; i++)
                canvas.Children.Add(new Line { X1 = 5, X2 = 5 + w, Y1 = 5 + h * i / 4, Y2 = 5 + h * i / 4,
                    Stroke = Brushes.LightSteelBlue, Opacity = .17 });
            foreach (int kib in new[] { item.L1, item.L2, item.L3 })
            {
                if (kib < 4 || kib > item.Limit * 1024) continue;
                double x = X(Math.Log2(kib / 4.0));
                canvas.Children.Add(new Line { X1 = x, X2 = x, Y1 = 0, Y2 = h + 10, Stroke = Brushes.LightSteelBlue,
                    StrokeDashArray = new DoubleCollection { 3, 3 }, Opacity = .55, ToolTip = SweepPoint.Size(kib) });
            }
            void Series(Func<SweepPoint, double> metric, double max, Brush ink, string unit)
            {
                var curve = new Polyline { Stroke = ink, StrokeThickness = 1.8 };
                canvas.Children.Add(curve);
                for (int i = 0; i < points.Length; i++)
                {
                    double v = metric(points[i]);
                    double y = 5 + h * (1 - v / max);
                    curve.Points.Add(new Point(X(i), y));
                    var dot = new Ellipse { Width = 6, Height = 6, Fill = ink,
                        ToolTip = $"{SweepPoint.Size(points[i].KiB)} · {v:N2} {unit}" };
                    Canvas.SetLeft(dot, X(i) - 3);
                    Canvas.SetTop(dot, y - 3);
                    canvas.Children.Add(dot);
                }
            }
            if (canvas == DelayGraph) Series(p => p.Ns, delay, Brushes.Orange, "нс");
            else
            {
                Series(p => p.Read, speed, Brushes.DeepSkyBlue, "МиБ/с");
                Series(p => p.Write, speed, Brushes.Aquamarine, "МиБ/с");
                Series(p => p.Copy, speed, Brushes.Plum, "МиБ/с");
            }
        }
    }

    void Stop()
    {
        stopping = true;
        Start.IsEnabled = false;
        Status.Text = "Остановка…";
        try { worker?.StandardInput.Close(); } catch (IOException) { }
    }

    async void Toggle(object sender, RoutedEventArgs e)
    {
        if (worker != null) { Stop(); return; }
        int limit = Limits[Limit.SelectedIndex];
        int threads = Threads.SelectedIndex + 1;
        var sweep = new MemorySweep(limit, threads, pending);
        Adaptive.IsEnabled = Export.IsEnabled = Import.IsEnabled = Threads.IsEnabled = false;
        History.IsEnabled = Limit.IsEnabled = false;
        History.SelectedIndex = -1;
        Start.Content = "Остановить";
        stopping = false;
        Status.Text = "Подготовка буферов…";
        Render(sweep.Snapshot());
        string mode = Adaptive.IsChecked == true ? "--adaptive" : "--fixed";
        var info = new ProcessStartInfo(System.IO.Path.Combine(AppContext.BaseDirectory, "MemCore.exe"), $"--sweep {limit} --threads {threads} {mode} --pipe")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true
        };
        try
        {
            worker = Process.Start(info) ?? throw new IOException("Не удалось запустить MemCore.");
            string last = "";
            while (await worker.StandardOutput.ReadLineAsync() is string line)
            {
                last = line;
                sweep.Accept(line);
                if (stopping) continue;
                if (line == "done") continue;
                Render(sweep.Snapshot());
                Status.Text = $"Измерено размеров буфера — {sweep.Samples.Count} из {SweepResult.Count(limit)}";
                Table.ScrollToBottom();
            }
            await worker.WaitForExitAsync();
            if (stopping || worker.ExitCode == 2) { Status.Text = "Измерение остановлено. Серия не сохранена."; return; }
            if (worker.ExitCode != 0 || !sweep.Complete)
            {
                var failure = MemCoreWindow.Finish(worker.ExitCode, last, false);
                Status.Text = failure.Title + ". " + failure.Detail;
                if (worker.ExitCode != 3 || last == "fault")
                    CrashLog.Write("MemCore sweep / exit or incomplete session", null, worker.ExitCode);
                return;
            }
            var completed = sweep.Snapshot();
            pending = null;
            UpdateTimingLabel();
            Export.IsEnabled = true;
            try
            {
                completed.Save(folder);
                var previous = SweepResult.Recent(folder).Where(x => x.Started != completed.Started).Take(99);
                History.ItemsSource = previous.Prepend(completed).ToList();
                History.SelectedIndex = 0;
                Status.Text = "Сохранено · " + Quality(completed);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Status.Text = "Замеры завершены. Не удалось обновить историю.";
            }
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            CrashLog.Write("MemCore sweep / launch or communication", ex);
            Status.Text = "Ошибка связи с MemCore. " + ex.Message;
        }
        finally
        {
            worker?.Dispose();
            worker = null;
            Adaptive.IsEnabled = Import.IsEnabled = Threads.IsEnabled = History.IsEnabled = Limit.IsEnabled = Start.IsEnabled = true;
            Start.Content = "Измерить";
            if (closePending) Close();
        }
    }
}
