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
    static readonly string[] Patterns = ["Шахматный", "Инверсия", "По индексу"];
    Process? worker;
    bool closeAfterStop;

    public MemCoreWindow()
    {
        InitializeComponent();
        WindowFit.Attach(this, 410, 410);
        Memory.ItemsSource = new[] { 1, 16, 64, 128, 256, 512 };
        Memory.SelectedIndex = 2;
        Passes.ItemsSource = Enumerable.Range(1, 20);
        Passes.SelectedIndex = 0;
        Closing += (_, e) =>
        {
            if (worker == null) return;
            e.Cancel = closeAfterStop = true;
            Stop();
        };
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
                when int.TryParse(kind, out int k) && k is >= 0 and < 3 =>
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
        var start = new ProcessStartInfo(exe, $"--mib {Memory.SelectedItem} --passes {passes} --pipe")
        {
            CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true
        };
        Options.IsEnabled = false;
        Bar.Value = 0;
        Percent.Text = "0 %";
        Stage.Text = "Запуск…";
        Details.Text = "";
        try
        {
            worker = Process.Start(start) ?? throw new IOException("Не удалось запустить MemCore.");
            RunButton.Content = "Остановить";
            string last = "";
            bool complete = false;
            while (await worker.StandardOutput.ReadLineAsync() is string line)
            {
                last = line;
                if (line.Split(' ') is ["progress", var percent, var pass, var kind, "0" or "1"]
                    && int.TryParse(percent, out int p) && p >= Bar.Value && p <= 100
                    && int.TryParse(kind, out int k) && k is >= 0 and < 3)
                {
                    bool reading = line.EndsWith('1');
                    complete = p == 100 && pass == passes.ToString() && k == 2 && reading;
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
            worker = null;
            Options.IsEnabled = RunButton.IsEnabled = true;
            RunButton.Content = "Запустить";
            if (closeAfterStop) Close();
        }
    }
}
