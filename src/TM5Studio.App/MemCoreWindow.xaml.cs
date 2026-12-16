using System.Diagnostics;
using System.IO;
using System.Windows;

namespace Studio;

public partial class MainWindow
{
    void OpenMemCore(object sender, RoutedEventArgs e)
    {
        if (vm.Idle) new MemCoreWindow(Path.Combine(Engine.Data, "MemCore"), monitor) { Owner = this }.ShowDialog();
    }
}

public partial class MemCoreWindow : Window
{
    readonly MemCoreHistory history;
    Process? worker;
    bool closeAfterStop;

    public MemCoreWindow() : this(Path.Combine(Engine.Data, "MemCore")) { }

    internal MemCoreWindow(string folder, SensorMonitor? monitor = null)
    {
        InitializeComponent();
        WindowFit.Attach(this, 465, 742, (w, _) => new Size(465, w < 580 ? 800 : 742));
        sensors = monitor;
        History.SelectionChanged += (_, _) => SelectedHistory();
        SelectedHistory();
        history = new(folder);
        RefreshHistory();
        Memory.ItemsSource = new object[] { 1, 16, 64, 128, 256, 512, 1024, 2048, 4096, 8192, 16384, 32768, 65536, "Авто" };
        Memory.SelectedIndex = 2;
        Passes.ItemsSource = Enumerable.Range(1, 20);
        Passes.SelectedIndex = 0;
        Threads.ItemsSource = Enumerable.Range(1, 16);
        Threads.SelectedIndex = Math.Clamp(Environment.ProcessorCount, 1, 4) - 1;
        Preset.ItemsSource = new[] { "Quick", "Standard", "Extreme", "Вручную" };
        Preset.SelectionChanged += (_, _) => ChoosePreset();
        Preset.SelectedIndex = 0;
        foreach (var box in new[] { Memory, Passes, Threads })
            box.SelectionChanged += (_, _) => { if (!applying) Preset.SelectedIndex = 3; };
        Closing += (_, e) =>
        {
            if (worker == null) return;
            e.Cancel = closeAfterStop = true;
            Stop();
        };
    }

    readonly List<RatePoint> rates = [];
    readonly List<HeatPoint> temperatures = [];
    readonly Stopwatch clock = new();
    readonly SensorMonitor? sensors;
    bool applying;

    void ChoosePreset()
    {
        if (Preset.SelectedIndex < 0 || Preset.SelectedIndex == 3) return;
        applying = true;
        int n = Preset.SelectedIndex;
        Memory.SelectedItem = n == 2 ? "Авто" : (object)(n == 0 ? 64 : 512);
        Passes.SelectedItem = n switch { 0 => 1, 1 => 3, _ => 10 };
        Threads.SelectedItem = Math.Clamp(Environment.ProcessorCount, 1, n == 0 ? 4 : 16);
        applying = false;
    }

    void RecordCpu()
    {
        if (!clock.IsRunning || sensors == null || (!sensors.Polling && temperatures.Count == 0)) return;
        var cpu = Sensors.CpuTemperature(sensors.Latest)?.Value;
        if (temperatures.Count == 512)
            for (int i = 510; i > 0; i -= 2) temperatures.RemoveAt(i);
        temperatures.Add(new(clock.ElapsedMilliseconds, cpu));
        ShowPlots(rates, temperatures, clock.ElapsedMilliseconds);
    }

    void ShowPlots(IReadOnlyList<RatePoint> speed, IReadOnlyList<HeatPoint> heat, long elapsed)
    {
        RatesChart.Update(speed, [], elapsed);
        HeatChart.Update([], heat, elapsed);
        ulong max = speed.Count > 0 ? speed.Max(x => Math.Max(x.Write, x.Read)) : 0;
        Scale.Text = max > 0 ? $"0–{max} МиБ/с · {elapsed / 1000.0:F2} с" : "Нет замеров";
        HeatLabel.Text = heat.LastOrDefault().Cpu is double current
            ? $"CPU · {current:F1} °C" : "CPU · нет данных";
        HeatHint.Text = heat.Any(x => x.Cpu.HasValue) ? $"0–150 °C · {elapsed / 1000.0:F2} с"
            : "Включите опрос в разделе «Датчики» до запуска";
    }

    void SelectedHistory()
    {
        if (clock.IsRunning) return;
        var item = History.SelectedItem as MemCoreEntry;
        RatesChart.ToolTip = HeatChart.ToolTip = item?.Summary;
        ShowPlots(item?.Rates ?? [], item?.Heat ?? [], item?.ElapsedMs ?? 0);
    }

    static (string Title, string Detail) Diagnose(string pass, string kind, string offset,
        string expected, string actual, string[] tail)
    {
        if (int.TryParse(kind, out int k) && k >= 0 && k < MemCoreProgress.Plan.Length &&
            ulong.TryParse(offset, out ulong address) && address % 8 == 0 &&
            ulong.TryParse(expected, System.Globalization.NumberStyles.HexNumber, null, out var a) &&
            ulong.TryParse(actual, System.Globalization.NumberStyles.HexNumber, null, out var b) && a != b &&
            tail.Length <= 2)
        {
            ulong mask = a ^ b;
            string bits = string.Join(", ", Enumerable.Range(0, 64).Where(i => (mask & (1UL << i)) != 0));
            var test = MemCoreProgress.Plan[k];
            string thread = tail.Length >= 1 ? $" · поток {tail[0]}" : "";
            string phase = tail.Length == 2 && int.TryParse(tail[1], out int op) && (uint)op < test.Phases.Length
                ? $" · {test.Phases[op]}" : "";
            return ("Обнаружено несовпадение",
                $"Проход {pass} · {test.Name}{phase}{thread} · смещение {address} байт\n" +
                $"Ожидалось 0x{expected} · прочитано 0x{actual}\n" +
                $"XOR 0x{mask:X16} · изменено битов {System.Numerics.BitOperations.PopCount(mask)}\n" +
                $"Номера битов от младшего (0–63) — {bits}");
        }
        return ("Сбой движка", "Некорректные данные о несовпадении.");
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
            (1, ["mismatch", var pass, var kind, var offset, var expected, var actual, .. var tail]) =>
                Diagnose(pass, kind, offset, expected, actual, tail),
            (3, ["pressure"]) => ("Остановка из-за нехватки памяти", "Осталось менее 256 МиБ доступной памяти или лимита выделения, либо опрос недоступен."),
            (2, ["stopped"]) => ("Остановлено", "Проверка прервана до завершения."),
            (3, ["busy"]) => ("Запуск отменён", "Закройте другой тест TM5 или MemCore и повторите попытку."),
            (3, ["memory" or "allocation"]) => ("Недостаточно памяти", "Уменьшите объём. Резерв при старте — 25 %, минимум 512 МиБ."),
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
        rates.Clear();
        temperatures.Clear();
        History.IsEnabled = false;
        RatesChart.ToolTip = HeatChart.ToolTip = "Текущий запуск";
        clock.Restart();
        ShowPlots(rates, temperatures, 0);
        if (sensors != null)
        {
            sensors.Changed += RecordCpu;
            RecordCpu();
        }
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
            bool configured = false, invalid = false;
            var progress = new MemCoreProgress(passes);
            while (await worker.StandardOutput.ReadLineAsync() is string line)
            {
                last = line;
                var fields = line.Split(' ');
                if (fields is ["config", "AVX2" or "SSE2", var memory, var team]
                    && int.TryParse(memory, out int mib) && mib > 0
                    && (requested == "auto" || requested == memory) && team == threads.ToString())
                {
                    configured = true;
                    Configuration.Text = $"{memory} МиБ · {team} пот. · {fields[1]}";
                    if (RunButton.IsEnabled) Stage.Text = $"Проход 1 из {passes}";
                    Details.Text = progress.Description;
                }
                if (fields is ["speed", var write, var read] && ulong.TryParse(write, out var written)
                    && ulong.TryParse(read, out var verified))
                {
                    rates.Add(new(clock.ElapsedMilliseconds, written, verified));
                    ShowPlots(rates, temperatures, clock.ElapsedMilliseconds);
                    Speed.Text = $"Запись {write} МиБ/с   ·   Сверка {read} МиБ/с";
                }
                if (fields[0] == "progress")
                {
                    if (!configured || fields.Length != 5 || !int.TryParse(fields[1], out int p)
                        || !int.TryParse(fields[2], out int pass) || !int.TryParse(fields[3], out int k)
                        || !int.TryParse(fields[4], out int phase) || !progress.Accept(pass, k, phase, p))
                    {
                        invalid = true;
                        continue;
                    }
                    Bar.Value = p;
                    Percent.Text = $"{p} %";
                    if (RunButton.IsEnabled) Stage.Text = $"Проход {progress.CurrentPass} из {passes}";
                    Details.Text = progress.Description;
                }
            }
            await worker.WaitForExitAsync();
            bool complete = progress.Complete && !invalid;
            (Stage.Text, Details.Text) = Finish(worker.ExitCode, last, complete);
            if (worker.ExitCode is < 0 or > 3 || last == "fault" ||
                (worker.ExitCode == 0 && (!complete || last != "passed")))
                CrashLog.Write("MemCore / unexpected exit or incomplete session", null, worker.ExitCode);
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Stage.Text = "Сбой запуска или связи";
            CrashLog.Write("MemCore / launch or communication", ex);
            Details.Text = ex.Message;
        }
        finally
        {
            clock.Stop();
            if (sensors != null) sensors.Changed -= RecordCpu;
            History.IsEnabled = true;
            worker?.Dispose();
            RefreshHistory(new(started, clock.ElapsedMilliseconds, requested, passes,
                Configuration.Text, Speed.Text, (int)Bar.Value, Stage.Text, Details.Text,
                Preset.Text, rates.ToArray(), temperatures.ToArray(), MemCoreProgress.Plan.Length));
            worker = null;
            Options.IsEnabled = RunButton.IsEnabled = true;
            RunButton.Content = "Запустить";
            if (closeAfterStop) Close();
        }
    }
}
