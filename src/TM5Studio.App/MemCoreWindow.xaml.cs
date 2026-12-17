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
    readonly string sweepFolder;
    readonly int? installedMiB = MemoryBudget.Installed();
    BufferAllocation? activeBuffer;

    void UpdateMemory()
    {
        static string Size(int? value) => value.HasValue ? $"{value:N0} МиБ" : "—";
        Testing.Text = Size(activeBuffer?.MiB ?? 0);
        if (MemoryState.Read() is not { } state)
        {
            Used.Text = Available.Text = "—";
            Reserve.Text = Size(activeBuffer?.Reserve);
            Installed.Text = $"Установлено {Size(installedMiB)} · нет данных Windows";
            Capacity.Text = "Не удалось оценить доступный объём.";
            return;
        }
        var budget = MemoryBudget.Calculate(state);
        int? hardware = installedMiB >= state.Total ? installedMiB - state.Total : null;
        Installed.Text = $"Установлено {Size(installedMiB)}   ·   Windows {Size(state.Total)}   ·   аппаратный резерв ≈ {Size(hardware)}";
        Used.Text = Size(budget.Used);
        Available.Text = Size(budget.Available);
        Reserve.Text = Size(activeBuffer?.Reserve ?? budget.Reserve);
        if (activeBuffer is { } buffer)
            Capacity.Text = $"Буфер {buffer.Pass}   ·   {100.0 * buffer.MiB / state.Total:F1} % памяти Windows   ·   проверяется только выделенный буфер";
        else if (!busy && CurrentAweBudget(state) is { } awe)
        {
            Reserve.Text = Size(awe.Reserve);
            Capacity.Text = awe.Describe((int)Memory.SelectedItem);
        }
        else
            Capacity.Text = $"Лимит теста сейчас {Size(budget.Limit)}   ·   свободный лимит выделения {Size(state.CommitFree)}";
    }

    AweBudget? CurrentAweBudget(MemoryState state) =>
        Awe.IsChecked == true && Memory.SelectedItem is int size && size <= PhysicalCoverage.LimitMiB
            ? AweBudget.Calculate(state, size, Renew.IsChecked == true ? Math.Max(1, Passes.SelectedIndex + 1) : 1,
                Environment.SystemPageSize)
            : null;

    void OpenDiagnostic(object sender, RoutedEventArgs e)
    {
        if (!busy) new DetectionWindow { Owner = this }.ShowDialog();
    }

    void OpenSweep(object sender, RoutedEventArgs e)
    {
        if (!busy) new SweepWindow(sweepFolder) { Owner = this }.ShowDialog();
    }
    Process? worker;
    bool closeAfterStop;

    public MemCoreWindow() : this(Path.Combine(Engine.Data, "MemCore")) { }

    internal MemCoreWindow(string folder, SensorMonitor? monitor = null)
    {
        InitializeComponent();
        fitContent = WindowFit.Attach(this, 465, 970, (w, _) => new Size(465,
            (w < 700 ? 1120 : 970) + (StopPanel.Visibility == Visibility.Visible ? (w < 700 ? 125 : 87) : 0) +
            (GrowthPanel.Visibility == Visibility.Visible ? (w < 610 ? 180 : 138) : 0)));
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => UpdateMemory();
        Loaded += (_, _) => { UpdateMemory(); timer.Start(); };
        Closed += (_, _) => timer.Stop();
        sensors = monitor;
        History.SelectionChanged += (_, _) => SelectedHistory();
        SelectedHistory();
        history = new(folder);
        planFolder = Path.Combine(folder, "Profiles");
        sweepFolder = Path.Combine(folder, "Sweeps");
        RefreshHistory();
        Memory.ItemsSource = new object[] { 1, 4, 16, 64, 128, 256, 512, 1024, 2048, 4096, 8192, 16384, 32768, 65536, "Авто" };
        Memory.SelectionChanged += (_, _) =>
        {
            // Increasing a previously enabled buffer must not silently lock more than 256 MiB.
            if (Memory.SelectedItem is int size && size > AweBudget.ExtendedAbove) Awe.IsChecked = false;
            UpdateAwe();
        };
        Awe.Checked += (_, _) => UpdateAwe();
        Awe.Unchecked += (_, _) => UpdateAwe();
        Memory.SelectedItem = 64;
        Passes.ItemsSource = Enumerable.Range(1, 20);
        Passes.SelectedIndex = 0;
        Renew.Checked += (_, _) =>
        {
            if (Passes.SelectedIndex == 0) Passes.SelectedIndex = 1;
            UpdateMemory();
        };
        Renew.Unchecked += (_, _) => UpdateMemory();
        Passes.SelectionChanged += (_, _) =>
        {
            if (Passes.SelectedIndex == 0) Renew.IsChecked = false;
            UpdateStopOptions();
            UpdateMemory();
        };
        Continuous.Checked += (_, _) => UpdateContinuous();
        Continuous.Unchecked += (_, _) => UpdateContinuous();
        Threads.ItemsSource = Enumerable.Range(1, 16).Cast<object>().Append("Авто").ToArray();
        Threads.SelectionChanged += (_, _) => UpdateHint();
        Threads.SelectedIndex = Math.Clamp(Environment.ProcessorCount, 1, 4) - 1;
        Preset.ItemsSource = new[] { "Quick", "Standard", "Extreme", "Вручную", "Gaming", "Overclock", "Retention", "Multi-Core", "Custom" };
        Preset.SelectionChanged += (_, _) => ChoosePreset();
        Preset.SelectedIndex = 0;
        foreach (var box in new[] { Memory, Passes, Threads })
            box.SelectionChanged += (_, _) => { if (!applying) Preset.SelectedIndex = 3; };
        Closing += (_, e) =>
        {
            if (!busy) return;
            e.Cancel = closeAfterStop = true;
            Stop();
        };
    }

    readonly List<RatePoint> rates = [];
    readonly List<HeatPoint> temperatures = [];
    readonly Stopwatch clock = new();
    readonly SensorMonitor? sensors;
    bool applying;

    void UpdateContinuous()
    {
        bool finite = Continuous.IsChecked != true;
        Passes.IsEnabled = Renew.IsEnabled = finite;
        if (!finite) Renew.IsChecked = false;
        UpdateAwe();
    }

    void UpdateAwe()
    {
        if (busy) return;
        Awe.IsEnabled = Continuous.IsChecked != true && Memory.SelectedItem is int size && size <= PhysicalCoverage.LimitMiB;
        if (!Awe.IsEnabled) Awe.IsChecked = false;
        UpdateStopOptions();
        UpdateMemory();
        CoverageLabel.Text = Continuous.IsChecked == true
            ? "Один буфер до остановки или лимита ошибок. Процент за текущий проход."
            : Awe.IsChecked == true
            ? "AWE заблокирует буфер на время проверки. Нужно право блокировки страниц."
            : "Для учёта уникальных страниц выберите до 1024 МиБ и включите AWE.";
    }

    readonly string planFolder;
    TestPlan selectedPlan = TestPlan.Default;

    void OpenPlan(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        int previous = Preset.SelectedIndex;
        var dialog = new PlanWindow(planFolder, selectedPlan) { Owner = this };
        bool accepted = dialog.ShowDialog() == true;
        applying = true;
        if (accepted)
        {
            selectedPlan = dialog.Result;
            Preset.SelectedIndex = 8;
            if (selectedPlan.Has(15) && Threads.SelectedIndex == 0) Threads.SelectedItem = 2;
        }
        else if (previous == 8) Preset.SelectedIndex = 3;
        applying = false;
        PlanLabel.Text = selectedPlan.Summary;
    }

    void ChoosePreset()
    {
        if (applying || Preset.SelectedIndex < 0 || Preset.SelectedIndex == 3) return;
        if (Preset.SelectedIndex == 8) { OpenPlan(this, new RoutedEventArgs()); return; }
        Continuous.IsChecked = false;
        applying = true;
        int n = Preset.SelectedIndex;
        selectedPlan = TestPlan.Preset(n);
        PlanLabel.Text = selectedPlan.Summary;
        Memory.SelectedItem = n == 2 ? "Авто" : (object)(n == 0 ? 64 : 512);
        Passes.SelectedItem = n switch { 0 or 6 => 1, 2 => 10, _ => 3 };
        Threads.SelectedItem = Math.Clamp(Environment.ProcessorCount, n == 7 ? 2 : 1, n == 0 ? 4 : 16);
        applying = false;
    }

    MemCoreTrace? trace;

    void RecordCpu()
    {
        if (!clock.IsRunning || sensors == null || (!sensors.Polling && temperatures.Count == 0)) return;
        var cpu = Sensors.CpuTemperature(sensors.Latest)?.Value;
        if (sensors.Polling && sensors.Latest.Length > 0)
            trace?.Sample(sensors.LastSampleTick, cpu, Sensors.RamTemperature(sensors.Latest));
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
        EventsButton.Visibility = !busy && (item?.Diagnostic != null || item?.Issues is { Length: > 0 and <= MemCoreErrors.Maximum })
            ? Visibility.Visible : Visibility.Collapsed;
        CompareButton.IsEnabled = !busy && item?.Performance?.Valid == true;
        MapButton.IsEnabled = !busy && item?.HasMap == true;
        RatesChart.ToolTip = HeatChart.ToolTip = item?.Summary;
        ShowGrowth(item?.Coverage, item?.StopAfter ?? 0, true);
        ShowPlots(item?.Rates ?? [], item?.Heat ?? [], item?.ElapsedMs ?? 0);
    }

    void ShowEvents(object sender, RoutedEventArgs e)
    {
        if (!busy && History.SelectedItem is MemCoreEntry item)
            new ErrorAnalysisWindow(item) { Owner = this }.ShowDialog();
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
        stopRequested = true;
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
            (3, ["privilege"]) => ("AWE недоступен", "Нет права блокировки страниц. Отключите AWE для обычного теста. Настройки Windows не менялись."),
            (3, ["awe-budget"]) => ("Недостаточный запас для AWE", "Не удалось подтвердить запас памяти и лимит выделения. Уменьшите буфер или число смен буфера."),
            (3, ["awe-allocation"]) => ("Не удалось выделить страницы AWE", "Уменьшите объём или отключите AWE для обычного теста."),
            (3, ["renewal"]) => ("Не удалось выделить новый буфер", "Предыдущий буфер освобождён. Проверьте запас памяти или уменьшите объём."),
            (3, ["memory" or "allocation"]) => ("Недостаточно памяти", "Уменьшите объём. Резерв при старте — 25 %, минимум 512 МиБ."),
            _ => ("Сбой движка", $"Нет подтверждённого результата. Код выхода {code}.")
        };

    bool busy;
    bool stopRequested;
    int? recommended;

    void UpdateHint()
    {
        Hint.Text = Threads.SelectedItem is string
            ? recommended is int n ? $"Автоподбор · {n} пот. по бенчмарку" : "Перед тестом пройдёт бенчмарк на 64 МиБ."
            : "Режим «Авто» оставляет 25 % памяти, минимум 512 МиБ.";
    }

    async void Toggle(object sender, RoutedEventArgs e)
    {
        if (busy) { Stop(); return; }
        var exe = Path.Combine(AppContext.BaseDirectory, "MemCore.exe");
        if (!File.Exists(exe))
        {
            Stage.Text = "Движок отсутствует";
            Details.Text = "В папке Studio не найден MemCore.exe. Проверьте комплектность сборки.";
            return;
        }
        bool benchmark = sender == BenchmarkButton;
        int limit = 1;
        if (!benchmark && (!int.TryParse(ErrorLimit.Text, out limit) || limit is < 1 or > MemCoreErrors.Maximum))
        {
            Stage.Text = "Укажите лимит от 1 до 1000";
            ErrorLimit.Focus();
            return;
        }
        if (!benchmark && selectedPlan.Has(15) && Threads.SelectedIndex == 0)
        {
            Stage.Text = "Для Cross Check нужны минимум два потока";
            return;
        }
        if (!benchmark && Awe.IsChecked == true &&
            (MemoryState.Read() is not { } state || CurrentAweBudget(state) is not { } budget ||
             budget.Limit < (int)Memory.SelectedItem))
        {
            (Stage.Text, Details.Text) = Finish(3, "awe-budget", false);
            UpdateMemory();
            return;
        }
        PlanButton.IsEnabled = ErrorOptions.IsEnabled = false;
        bool automatic = Threads.SelectedItem is string;
        busy = true;
        EventsButton.Visibility = Visibility.Collapsed;
        MapButton.IsEnabled = false;
        StopPanel.IsEnabled = Awe.IsEnabled = false;
        stopRequested = false;
        Renew.IsEnabled = DiagnosticButton.IsEnabled = Options.IsEnabled = History.IsEnabled = BenchmarkButton.IsEnabled = CompareButton.IsEnabled = SweepButton.IsEnabled = false;
        RunButton.Content = "Остановить";
        try
        {
            if (benchmark || (automatic && recommended == null))
            {
                var result = await Benchmark(exe);
                RefreshHistory(result);
                if (result.Performance == null || stopRequested) return;
                recommended = result.Performance.Threads;
                if (benchmark)
                {
                    Threads.SelectedItem = "Авто";
                    UpdateHint();
                    return;
                }
            }
            if (stopRequested) return;
            bool continuous = Continuous.IsChecked == true;
            var passes = continuous ? 1 : (int)Passes.SelectedItem;
            var requested = Memory.SelectedItem is int size ? size.ToString() : "auto";
            int threads = automatic ? recommended!.Value : (int)Threads.SelectedItem;
            if (selectedPlan.Has(15)) threads = Math.Max(2, threads);
            bool renew = Renew.IsChecked == true;
            bool awe = Awe.IsChecked == true;
            string profile = Preset.Text + (awe ? " · AWE" : "") + (renew ? " · новый буфер" : "");
            RefreshHistory(await RunOnce(exe, requested, passes, threads,
                profile, 0, 1, renew, awe, awe ? StopAfter.SelectedIndex : 0, limit, continuous));
        }
        finally
        {
            busy = false;
            StopPanel.IsEnabled = true;
            PlanButton.IsEnabled = ErrorOptions.IsEnabled = true;
            Awe.IsEnabled = Continuous.IsChecked != true && Memory.SelectedItem is int sizeMiB && sizeMiB <= PhysicalCoverage.LimitMiB;
            Renew.IsEnabled = Continuous.IsChecked != true;
            DiagnosticButton.IsEnabled = Options.IsEnabled = History.IsEnabled = BenchmarkButton.IsEnabled = RunButton.IsEnabled = SweepButton.IsEnabled = true;
            RunButton.Content = "Запустить";
            UpdateMemory();
            UpdateHint();
            SelectedHistory();
            if (closeAfterStop) Close();
        }
    }

    async Task<MemCoreEntry> Benchmark(string exe)
    {
        var started = DateTimeOffset.Now;
        var elapsed = Stopwatch.StartNew();
        var schedule = MemCoreBenchmark.Schedule(Environment.ProcessorCount);
        var results = new List<MemCorePerformance>();
        var graph = new List<RatePoint>();
        var heat = new List<HeatPoint>();
        MemCoreEntry? last = null;
        for (int i = 0; i < schedule.Length; i++)
        {
            var offset = elapsed.ElapsedMilliseconds;
            last = await RunOnce(exe, MemCoreBenchmark.Size.ToString(), 1, schedule[i], "Бенчмарк", i, schedule.Length);
            heat.AddRange(temperatures.Select(t => t with { Ms = t.Ms + offset }));
            if (last.Performance == null || stopRequested)
            {
                if (stopRequested && last.Performance != null)
                {
                    Stage.Text = "Остановлено";
                    Details.Text = "Серия измерений прервана.";
                }
                return last with { Started = started, ElapsedMs = elapsed.ElapsedMilliseconds,
                    Title = Stage.Text, Detail = Details.Text, Performance = null, Rates = graph.ToArray(), Heat = heat.ToArray() };
            }
            results.Add(last.Performance);
            var team = last.Performance.Summary;
            graph.Add(new(elapsed.ElapsedMilliseconds, (ulong)team.Write, (ulong)team.Verify));
        }
        var choice = MemCoreBenchmark.Select(results);
        var best = choice.Summary;
        Configuration.Text = $"{choice.MiB} МиБ · {choice.Threads} пот. · {choice.Simd}";
        Speed.Text = $"Запись {best.Write:F0} МиБ/с   ·   Сверка {best.Verify:F0} МиБ/с";
        Details.Text = $"Рекомендация — {choice.Threads} пот. · {choice.Total:F1} мс за проход. Результаты всех режимов доступны в «Метрики».";
        return last! with { Started = started, ElapsedMs = elapsed.ElapsedMilliseconds,
            Detail = Details.Text, Configuration = Configuration.Text, Speed = Speed.Text,
            Performance = choice, Rates = graph.ToArray(), Heat = heat.ToArray() };
    }

    async Task<MemCoreEntry> RunOnce(string exe, string requested, int passes, int threads,
        string profile, int index, int runs, bool renew = false, bool awe = false, int threshold = 0,
        int limit = 1, bool continuous = false)
    {
        var errors = new MemCoreErrors(limit, threads);
        bool recheck = runs == 1 && Recheck.IsChecked == true;
        trace = runs == 1 ? new MemCoreTrace(recheck) : null;
        var plan = runs == 1 ? selectedPlan : TestPlan.Default;
        var stats = runs == 1 ? new AlgorithmStats(plan) : null;
        int algorithmCount = plan.Ids.Length;
        var progress = new MemCoreProgress(passes, continuous, plan);
        ErrorCounter.Text = $"Ошибок 0 / {limit}";
        var metrics = new MemCoreMetrics(passes, plan);
        var buffers = new BufferSession(renew, passes, requested == "auto");
        var coverage = new CoverageSession(awe, renew, passes, threshold, map: awe);
        bool autoStopped = false;
        ShowGrowth(null, 0, false);
        string mode = awe ? (renew ? "--awe-renew" : "--awe") : (renew ? "--renew" : "--report");
        if (threshold > 0) mode += $" --stop-after {threshold}";
        if (awe) mode += " --map";
        if (trace != null) mode += $" --max-errors {limit} " + (recheck ? "--recheck" : "--trace") + " " + plan.Arguments;
        CoverageLabel.Text = awe ? "AWE · ожидание первого полного прохода…" : "Обычный буфер · физические страницы не отслеживаются.";
        MemCorePerformance? performance = null;
        int measuredSize = 0;
        string simd = "";
        string Label(int pass) => continuous ? $"До остановки · проход {pass}" : runs == 1 ? $"Проход {pass} из {passes}" : $"Бенчмарк · {index + 1} из {runs}";
        var started = DateTimeOffset.Now;
        rates.Clear();
        temperatures.Clear();

        RatesChart.ToolTip = HeatChart.ToolTip = "Текущий запуск";
        clock.Restart();
        ShowPlots(rates, temperatures, 0);
        if (sensors != null)
        {
            sensors.Changed += RecordCpu;
            RecordCpu();
        }
        var start = new ProcessStartInfo(exe, $"--mib {requested} --passes {(continuous ? "continuous" : passes.ToString())} --threads {threads} {mode} --pipe")
        {
            CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true
        };
        Bar.Value = index * 100 / runs;
        Percent.Text = $"{Bar.Value} %";
        Stage.Text = "Запуск…";
        Details.Text = "";
        Configuration.Text = $"{requested} · {threads} пот.";
        Speed.Text = "Запись —   ·   Сверка —";
        try
        {
            worker = Process.Start(start) ?? throw new IOException("Не удалось запустить MemCore.");
            RunButton.Content = "Остановить";
            string last = "";
            bool configured = false, invalid = false;
            while (await worker.StandardOutput.ReadLineAsync() is string line)
            {
                if (continuous && invalid && !stopRequested) Stop();
                last = line;
                var fields = line.Split(' ');
                if (fields is ["config", "AVX2" or "SSE2", var memory, var team]
                    && int.TryParse(memory, out int mib) && mib > 0
                    && (requested == "auto" || requested == memory) && team == threads.ToString())
                {
                    if (configured) invalid = true;
                    configured = true;
                    measuredSize = mib;
                    simd = fields[1];
                    Configuration.Text = $"{memory} МиБ · {team} пот. · {fields[1]}";
                    if (RunButton.IsEnabled) Stage.Text = Label(1);
                    Details.Text = progress.Description;
                }
                if (fields[0] == "coverage")
                {
                    if (!progress.AtBoundary || !coverage.Accept(fields, progress.CompletedPasses, buffers.Active))
                        invalid = true;
                    else
                    {
                        CoverageLabel.Text = coverage.Result!.Summary;
                        ShowGrowth(coverage.Result, threshold, false);
                    }
                    continue;
                }
                if (fields[0] is "buffer" or "released")
                {
                    if (!configured || coverage.ShouldStop || !progress.AtBoundary || !coverage.Ready(progress.CompletedPasses) || !buffers.Accept(fields, measuredSize, progress.CompletedPasses))
                    {
                        invalid = true;
                        continue;
                    }
                    activeBuffer = buffers.Active;
                    UpdateMemory();
                    if (activeBuffer is { } b)
                        Configuration.Text = $"{b.MiB} МиБ · {threads} пот. · {simd}";
                    else Details.Text = "Повторная проверка запаса памяти…";
                    continue;
                }
                if (fields[0] == "timing")
                {
                    if (stats == null || activeBuffer == null || !stats.Timing(fields, progress)) invalid = true;
                    continue;
                }
                if (fields is ["wait", var id, var seconds] && id == progress.Kind.ToString() &&
                    int.TryParse(seconds, out int left) && left is > 0 and <= 300)
                {
                    Details.Text = $"{progress.Description} · осталось {left} с";
                    continue;
                }
                if (fields[0] is "issue" or "mismatch")
                {
                    if (activeBuffer == null || !(trace != null
                            ? trace.Accept(fields, errors, progress, activeBuffer.MiB)
                            : fields[0] == "mismatch" && errors.Accept(line, progress, activeBuffer.MiB)))
                        invalid = true;
                    else if (trace != null) stats!.Issue(progress.Kind, trace.LastMs);
                    ErrorCounter.Text = $"Ошибок {errors.Count} / {limit}";
                    continue;
                }
                if (!continuous && fields[0] == "metric") metrics.Add(fields);
                if (fields is ["speed", var write, var read] && ulong.TryParse(write, out var written)
                    && ulong.TryParse(read, out var verified))
                {
                    if (continuous && rates.Count == 220) rates.RemoveRange(0, 110);
                    rates.Add(new(clock.ElapsedMilliseconds, written, verified));
                    ShowPlots(rates, temperatures, clock.ElapsedMilliseconds);
                    Speed.Text = $"Запись {write} МиБ/с   ·   Сверка {read} МиБ/с";
                }
                if (fields[0] == "progress")
                {
                    if (!configured || coverage.ShouldStop || !coverage.Ready(progress.CompletedPasses) || activeBuffer == null || fields.Length != 5 || !int.TryParse(fields[1], out int p)
                        || !int.TryParse(fields[2], out int pass) || !int.TryParse(fields[3], out int k)
                        || !int.TryParse(fields[4], out int phase) || (renew && activeBuffer.Pass != pass) || !progress.Accept(pass, k, phase, p))
                    {
                        invalid = true;
                        continue;
                    }
                    if (stats != null && !stats.CompletePhase(k, phase, activeBuffer.MiB)) invalid = true;
                    if (!invalid && trace != null && MemCoreProgress.Reads(k, phase) &&
                        (k != 11 || phase == MemCoreProgress.Plan[k].Phases.Length - 1))
                        trace.VerifiedBuffer = activeBuffer.Pass;
                    Bar.Value = (index * 100 + p) / runs;
                    Percent.Text = $"{Bar.Value} %";
                    if (RunButton.IsEnabled) Stage.Text = Label(continuous ? pass : progress.CurrentPass);
                    Details.Text = progress.Description;
                    if (continuous && progress.AtBoundary) await System.Windows.Threading.Dispatcher.Yield();
                }
            }
            await worker.WaitForExitAsync();
            var measured = metrics.Finish(measuredSize, threads, simd);
            bool complete = coverage.Complete && buffers.Complete && progress.Complete && !invalid && measured != null &&
                rates.Count == passes * algorithmCount;
            int completed = progress.CompletedPasses;
            autoStopped = !stopRequested && !invalid && progress.AtBoundary && buffers.Active != null &&
                metrics.HasPasses(completed) && rates.Count == completed * algorithmCount &&
                coverage.ConfirmStop(worker.ExitCode, last, completed);
            (Stage.Text, Details.Text) = Finish(worker.ExitCode, last, complete);
            if (errors.Count > 0 && worker.ExitCode == 1 && !invalid)
            {
                if (limit == 1 && (last == errors.Issues[0] || last == "limit 1")) Stage.Text = "Обнаружено несовпадение";
                else if (errors.Count == limit && last == $"limit {limit}") Stage.Text = "Достигнут лимит ошибок";
                else if (errors.Count < limit && complete && last == $"errors {errors.Count}") Stage.Text = "Завершено с ошибками";
                else if (coverage.ShouldStop && last == $"plateau-errors {errors.Count}") Stage.Text = "Нет новых страниц";
            }
            if (autoStopped)
            {
                Stage.Text = "Автоостановка · нет новых страниц";
                Details.Text = $"Завершено проходов {completed} из {passes}. Без прироста подряд — {threshold}. " +
                    "В выполненных проходах несовпадений нет.";
            }
            else if (worker.ExitCode == 6 && stopRequested)
                (Stage.Text, Details.Text) = Finish(2, "stopped", false);
            if (errors.Count == 0 && complete && worker.ExitCode == 0 && last == "passed")
            {
                if (buffers.Allocations.All(b => b.MiB == measuredSize))
                    performance = measured! with { Renewed = renew, Physical = awe };
                else Details.Text += " Объём менялся, сравнение времени недоступно.";
                if (renew && !awe) Details.Text += $" Выделений — {buffers.Allocations.Count}. Физические страницы могут повторяться.";
            }
            if (!complete && worker.ExitCode == 0 && last == "passed")
                Details.Text = "Получены не все этапы или замеры. Проверьте, что Studio и MemCore из одной сборки.";
            bool expectedExit = worker.ExitCode is >= 0 and <= 3 || autoStopped || (worker.ExitCode == 6 && stopRequested);
            if (!expectedExit || last == "fault" ||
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
            activeBuffer = null;
            UpdateMemory();
            clock.Stop();
            if (sensors != null) sensors.Changed -= RecordCpu;
            worker?.Dispose();
            worker = null;
        }
        if (awe && performance == null && !autoStopped) CoverageLabel.Text = "AWE · нет подтверждённого итога.";
        string detail = Details.Text;
        if (errors.Count > 0)
        {
            performance = null;
            autoStopped = false;
            if (Stage.Text == "Завершено") Stage.Text = "Сбой протокола";
            Stage.Text += $" · {errors.Count} из {limit}";
            detail = $"Ошибок {errors.Count} из {limit}. Первое несовпадение\n" +
                Finish(1, errors.Issues[0], false).Detail;
            Details.Text = detail + "\n" + MemCoreErrors.Describe(errors.Bits);
        }
        if (continuous) profile = "До остановки";
        if (continuous) Details.Text = $"Полных проходов — {progress.CompletedPasses}. " + Details.Text;
        var diagnostic = trace?.Finish(progress.CompletedPasses);
        trace = null;
        return new(started, clock.ElapsedMilliseconds, requested, continuous ? progress.CompletedPasses : passes,
            Configuration.Text, Speed.Text, (int)Bar.Value, Stage.Text, detail,
            profile, rates.ToArray(), temperatures.ToArray(), algorithmCount, performance, runs == 1 ? buffers.Allocations.ToArray() : null,
            performance != null || autoStopped ? coverage.Result : null, threshold, autoStopped, errors.First,
            limit, continuous, errors.Count > 0 ? errors.Issues.ToArray() : null, errors.Count > 0 ? errors.Bits : null, diagnostic, runs == 1 ? plan : null, stats?.Snapshot());
    }

    void OpenMap(object sender, RoutedEventArgs e)
    {
        if (!busy && History.SelectedItem is MemCoreEntry { HasMap: true } item)
            new MemoryMapWindow(item) { Owner = this }.ShowDialog();
    }

    void Compare(object sender, RoutedEventArgs e)
    {
        if (History.SelectedItem is MemCoreEntry { Performance.Valid: true } item)
            new PerformanceWindow(item, History.Items.Cast<MemCoreEntry>()) { Owner = this }.ShowDialog();
    }
}
