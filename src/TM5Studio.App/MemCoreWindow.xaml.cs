using System.Diagnostics;
using System.IO;
using System.Windows;

namespace Studio;

public partial class MainWindow
{
    void OpenMemCore(object sender, RoutedEventArgs e)
    {
        if (vm.Idle) new MemCoreWindow { Owner = this }.ShowDialog();
    }
}

public partial class MemCoreWindow : Window
{
    static readonly string[] Patterns = ["Шахматный", "Инверсия", "По индексу", "Бегущая единица", "Бегущий ноль"];
    readonly MemCoreHistory history;
    Process? worker;
    bool closeAfterStop;

    public MemCoreWindow() : this(Path.Combine(Engine.Data, "MemCore")) { }

    internal MemCoreWindow(string folder)
    {
        InitializeComponent();
        WindowFit.Attach(this, 455, 640, (w, _) => new Size(455, w < 550 ? 680 : 640));
        history = new(folder);
        RefreshHistory();
        Memory.ItemsSource = new object[] { 1, 16, 64, 128, 256, 512, "Авто" };
        Memory.SelectedIndex = 2;
        Passes.ItemsSource = Enumerable.Range(1, 20);
        Passes.SelectedIndex = 0;
        Threads.ItemsSource = Enumerable.Range(1, 16);
        Threads.SelectedIndex = Math.Clamp(Environment.ProcessorCount, 1, 4) - 1;
        Closing += (_, e) =>
        {
            if (worker == null) return;
            e.Cancel = closeAfterStop = true;
            Stop();
        };
    }

    void RefreshHistory(MemCoreEntry? entry = null)
    {
        try
        {
            if (entry != null) history.Save(entry);
            var items = history.Recent().ToArray();
            History.ItemsSource = items;
            History.SelectedIndex = items.Length == 0 ? -1 : 0;
            Notice.Text = items.Length == 0 ? "Пока нет запусков" : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notice.Text = entry == null ? "История недоступна" : "Ошибка записи или чтения истории";
        }
    }

    void Stop()
    {
        RunButton.IsEnabled = false;
        Stage.Text = "Остановка…";
        // EOF also reaches the worker if Studio exits unexpectedly.
        try { worker?.StandardInput.Close(); }
        catch (IOException) { }
    }

    internal static (string Title, string Detail) Finish(int code, string last, bool complete)
        => (code, last.Split(' ')) switch
        {
            (0, ["passed"]) when complete => ("Завершено", "В проверенном буфере несовпадений не найдено."),
            (1, ["mismatch", var pass, var kind, var offset, var expected, var actual])
                when int.TryParse(kind, out int k) && k >= 0 && k < Patterns.Length =>
                ("Обнаружено несовпадение", $"Проход {pass} · {Patterns[k]} · смещение {offset} байт\nОжидалось 0x{expected}\nПрочитано 0x{actual}"),
            (2, ["stopped"]) => ("Остановлено", "Проверка прервана до завершения."),
            (3, ["busy"]) => ("Запуск отменён", "Закройте другой тест TM5 или MemCore и повторите попытку."),
            (3, ["memory" or "allocation"]) => ("Недостаточно памяти", "Уменьшите объём. Перед стартом нужен запас 512 МиБ доступной памяти и лимита выделения."),
            _ => ("Сбой движка", $"Нет подтверждённого результата. Код выхода {code}.")
        };

    async void Toggle(object sender, RoutedEventArgs e)
    {
        if (worker != null) { Stop(); return; }
        var exe = Path.Combine(AppContext.BaseDirectory, "MemCore.exe");
        if (!File.Exists(exe))
        {
            Stage.Text = "Движок отсутствует";
            Details.Text = "В папке Studio не найден MemCore.exe. Проверьте комплектность сборки.";
            return;
        }
        var passes = (int)Passes.SelectedItem;
        var requested = Memory.SelectedItem is int size ? size.ToString() : "auto";
        var threads = (int)Threads.SelectedItem;
        var started = DateTimeOffset.Now;
        var clock = Stopwatch.StartNew();
        var start = new ProcessStartInfo(exe, $"--mib {requested} --passes {passes} --threads {threads} --pipe")
        {
            CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true
        };
        Options.IsEnabled = false;
        Bar.Value = 0;
        Percent.Text = "0 %";
        Stage.Text = "Запуск…";
        Details.Text = "";
        Configuration.Text = $"{Memory.SelectedItem} · {threads} пот.";
        Speed.Text = "Запись —   ·   Сверка —";
        try
        {
            worker = Process.Start(start) ?? throw new IOException("Не удалось запустить MemCore.");
            RunButton.Content = "Остановить";
            string last = "";
            bool complete = false, configured = false;
            int steps = 0;
            while (await worker.StandardOutput.ReadLineAsync() is string line)
            {
                last = line;
                var fields = line.Split(' ');
                if (fields is ["config", "AVX2" or "SSE2", var memory, var team]
                    && int.TryParse(memory, out int mib) && mib is >= 1 and <= 512
                    && (requested == "auto" || requested == memory) && team == threads.ToString())
                {
                    configured = true;
                    Configuration.Text = $"{memory} МиБ · {team} пот. · {fields[1]}";
                }
                if (fields is ["speed", var write, var read] && ulong.TryParse(write, out _)
                    && ulong.TryParse(read, out _))
                    Speed.Text = $"Запись {write} МиБ/с   ·   Сверка {read} МиБ/с";
                if (fields is ["progress", var percent, var pass, var kind, "0" or "1"]
                    && int.TryParse(percent, out int p) && p >= Bar.Value && p <= 100
                    && int.TryParse(kind, out int k) && k >= 0 && k < Patterns.Length)
                {
                    bool reading = fields[4] == "1";
                    int total = passes * Patterns.Length * 2;
                    if (configured && pass == (steps / (Patterns.Length * 2) + 1).ToString()
                        && k == steps / 2 % Patterns.Length && reading == (steps % 2 == 1)
                        && p == (steps + 1) * 100 / total) steps++;
                    complete = steps == total && p == 100;
                    Bar.Value = p;
                    Percent.Text = $"{p} %";
                    if (RunButton.IsEnabled) Stage.Text = $"Проход {pass} из {passes}";
                    Details.Text = Patterns[k] + (reading ? " · сверка" : " · запись");
                }
            }
            await worker.WaitForExitAsync();
            (Stage.Text, Details.Text) = Finish(worker.ExitCode, last, complete);
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Stage.Text = "Сбой запуска или связи";
            Details.Text = ex.Message;
        }
        finally
        {
            worker?.Dispose();
            RefreshHistory(new(started, clock.ElapsedMilliseconds, requested, passes,
                Configuration.Text, Speed.Text, (int)Bar.Value, Stage.Text, Details.Text));
            worker = null;
            Options.IsEnabled = RunButton.IsEnabled = true;
            RunButton.Content = "Запустить";
            if (closeAfterStop) Close();
        }
    }
}
