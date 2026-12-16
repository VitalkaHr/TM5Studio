using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Studio;

public record Preferences(string Folder, int Profile, int Time, int Mode, bool AutoMinimize = true, bool Sounds = true, TestOptions? Options = null);

public class Dashboard : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public void RefreshElapsed() => PropertyChanged?.Invoke(this, new(nameof(Elapsed)));
    public void Refresh() => PropertyChanged?.Invoke(this, new(null));
    public string Location { get; set; } = "";
    public bool Idle { get; set; } = true;
    public int Threads => Environment.ProcessorCount;
    public string Used { get; private set; } = "—";
    public string Free { get; private set; } = "—";
    public string Percent { get; private set; } = "—";
    public string Elapsed => Clock.Elapsed.ToString(@"hh\:mm\:ss");
    public Stopwatch Clock { get; } = new();
    [DllImport("kernel32.dll")]
    static extern bool GlobalMemoryStatusEx([In, Out] ulong[] data);
    public double? Measure()
    {
        ulong[] data = [64, 0, 0, 0, 0, 0, 0, 0];
        if (!GlobalMemoryStatusEx(data) || data[1] == 0) { Used = Free = Percent = "—"; return null; }
        var total = data[1] / 1073741824d;
        var free = data[2] / 1073741824d;
        var ratio = 1 - free / total;
        Used = $"{total - free:F1} из {total:F1} ГБ";
        Free = $"{free:F1} ГБ";
        Percent = ratio.ToString("P0");
        return ratio;
    }
}

public partial class MainWindow : Window
{
    readonly Dashboard vm = new();
    readonly string settings = Path.Combine(Engine.Data, "settings.json");
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Stopwatch uptime = Stopwatch.StartNew();
    Hardware info = Hardware.Empty("Чтение оборудования…");
    HardwareWindow? details;
    SensorWindow? sensors;
    double? package;
    RunCapture? capture;
    RunCheckpoint? checkpoint;
    bool checkpointWarning;
    bool sessionTemperatureObserved;
    double? lastPeak;
    RunHistoryWindow? historyWindow;
    void ShowHistory(object sender, RoutedEventArgs e)
    {
        if (historyWindow != null)
        {
            historyWindow.WindowState = WindowState.Normal;
            historyWindow.Activate();
            return;
        }
        var window = new RunHistoryWindow(Path.Combine(Engine.Data, "Runs")) { Owner = this };
        historyWindow = window;
        window.Closed += (_, _) => historyWindow = null;
        window.Show();
    }
    void ShowSensors(object sender, RoutedEventArgs e)
    {
        if (sensors != null) { sensors.WindowState = WindowState.Normal; sensors.Activate(); return; }
        sensors = new SensorWindow(monitor) { Owner = this };
        sensors.Closed += (_, _) => sensors = null;
        sensors.Show();
    }
    readonly SensorMonitor monitor = new();
    void SensorChanged()
    {
        if (closed) return;
        var cpu = Sensors.CpuTemperature(monitor.Latest);
        package = cpu?.Value;
        temperatureAge.Restart();
        if (capture != null && vm.Clock.IsRunning)
        {
            sessionTemperatureObserved = true;
            capture.Observe(vm.Clock.Elapsed.TotalSeconds, package, vm.Measure() * 100);
        }
        CheckGuard();
        SessionCpu.ToolTip = monitor.Polling
            ? (cpu?.Name ?? "Нет температуры CPU") + " · Нажмите для остановки опроса"
            : "Запустить опрос с правами администратора";
        TempDetail.ToolTip = monitor.Status.Length > 0 ? monitor.Status : cpu?.Name;
        UpdateTemperature();
    }
    Telemetry? telemetry;
    bool closed;
    async void StartMonitoring(object sender, RoutedEventArgs e)
    {
        Loaded -= StartMonitoring;
        CrashLog.Stage = "Monitoring / PDH initialization";
        var hardware = Task.Run(Hardware.Load);
        var counters = await Task.Run(() => new Telemetry());
        if (closed) { counters.Dispose(); return; }
        telemetry = counters;
        CrashLog.Stage = "Monitoring / WMI hardware";
        info = await hardware;
        if (closed) return;
        Passport.DataContext = info;
        if (details != null) details.DataContext = info;
        CrashLog.Stage = "Running";
    }
    void ShowHardware(object sender, RoutedEventArgs e)
    {
        if (details == null)
        {
            details = new HardwareWindow(info) { Owner = this };
            details.Closed += (_, _) => details = null;
            details.Show();
        }
        else { details.WindowState = WindowState.Normal; details.Activate(); }
    }
    EventWaitHandle? stop;
    Guid id;
    bool ready, stopping;
    JournalTail journal = new();
    readonly Action refreshLayout;
    public MainWindow() : this(ComputerProfile.Local(Engine.Data)) { }
    internal MainWindow(ComputerProfile profile)
    {
        computer = profile;
        CrashLog.Stage = "Main window / XAML";
        InitializeComponent();
        CrashLog.Stage = "Main window / settings";
        refreshLayout = WindowFit.Attach(this, 0, 0, Adapt);
        DataContext = vm;
        Passport.DataContext = info;
        ComputerTitle.Text = computer.Read();
        Preferences? pref = null;
        try { pref = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(settings)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        vm.Location = Engine.RestorePath(pref?.Folder);
        if (Engine.Portable) VersionTag.Text += "  Portable";
        Profile.ItemsSource = Engine.Profiles;
        Profile.SelectedIndex = pref != null && (uint)pref.Profile < Engine.Profiles.Length ? pref.Profile : Math.Max(0, Array.IndexOf(Engine.Profiles, "Universal 2 @ LMhz"));
        Duration.ItemsSource = Engine.Minutes.Select(m => $"{m} мин").ToArray();
        Duration.SelectedIndex = pref != null && (uint)pref.Time < Engine.Minutes.Length ? pref.Time : 1;
        Mode.ItemsSource = new[] { "VirtualAlloc  ·  без AWE", "Авто  ·  настройки TM5" };
        Mode.SelectedIndex = pref?.Mode == 1 ? 1 : 0;
        AutoMinimize.IsChecked = pref?.AutoMinimize ?? true;
        Sounds.IsChecked = pref?.Sounds ?? true;
        options = pref?.Options ?? new();
        monitor.Changed += SensorChanged;
        Loaded += StartMonitoring;
        Closed += (_, _) => { closed = true; monitor.Stop(); timer.Stop(); telemetry?.Dispose(); };
        Logs.IsEnabled = false;
        ready = true;
        CrashLog.Stage = "Main window / validation and first refresh";
        Validate();
        Navigate(true);
        Tick();
        CrashLog.Stage = "Main window / layout";
        timer.Tick += (_, _) => Tick();
        timer.Start();
        Closing += (_, e) =>
        {
            if (vm.Idle) return;
            e.Cancel = true;
            if (MessageBox.Show("Остановить тест перед закрытием? После остановки закройте окно ещё раз.", "TM5 Studio", MessageBoxButton.YesNo) == MessageBoxResult.Yes) RequestStop();
        };
    }

    readonly Stopwatch lastUpdate = new();
    bool observedErrors, sessionComplete;
    void DisplayProgress(TestProgress? progress)
    {
        if (vm.Clock.IsRunning && capture?.Errors.Observe(vm.Clock.Elapsed.TotalSeconds, progress, sequence) == true)
            TempGraph.MarkError(uptime.Elapsed.TotalSeconds);
        CycleValue.Text = progress?.Cycle?.ToString() ?? "—";
        StepValue.Text = progress?.Position ?? "—";
        ErrorValue.Text = progress?.Errors?.ToString() ?? "—";
        TimeValue.Text = progress?.Remaining ?? "—";
        ErrorValue.Foreground = progress?.Errors > 0 ? Brushes.Salmon : Foreground;
        DrawSequence(progress, sessionComplete);
        if (progress?.Errors > 0)
        {
            observedErrors = true;
            Notify(Result.Errors);
        }
        if (minimizePending && !stopping && progress is { Cycle: > 0, Step: not null, Errors: 0 })
        {
            minimizePending = false;
            windows?.Minimize();
        }
        if (progress == null) lastUpdate.Reset();
        else lastUpdate.Restart();
    }

    void Tick()
    {
        var now = uptime.Elapsed.TotalSeconds;
        UpdateTemperature();
        if (vm.Idle) RefreshPlan();
        else CheckGuard();
        var ram = vm.Measure();
        var (cpu, pages) = telemetry?.Sample() ?? (null, null);
        CpuValue.Text = cpu is double load ? $"{load:F0} %" : "—";
        TempValue.Text = package is double current ? $"{current:F0} °C" : "—";
        TempGraph.Update(now, package);
        if (vm.Clock.IsRunning && capture != null && checkpoint != null)
        {
            var elapsed = vm.Clock.Elapsed.TotalSeconds;
            capture.Observe(elapsed, sessionTemperatureObserved ? package : null, ram * 100);
            checkpoint.Tick(capture, elapsed);
            if (!checkpointWarning && checkpoint.Error is string error)
            {
                checkpointWarning = true;
                MessageBox.Show(this, "Не удалось сохранить промежуточные показания. Тест продолжается.\\n" + error,
                    "TM5 Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        ShowTemperaturePeak();
        CpuDetail.Text = info.Processor.Replace("(R)", "").Replace("(TM)", "");
        CpuDetail.ToolTip = info.Processor + " · " + info.Cores;
        CpuPeak.Text = "Пик  " + CpuGraph.Update(now, cpu) + (CpuGraph.HasData ? " %" : "");
        RamValue.Text = vm.Used;
        RamDetail.Text = $"{vm.Percent}   ·   Свободно {vm.Free}";
        RamPeak.Text = "Пик  " + RamGraph.Update(now, ram * 100) + (RamGraph.HasData ? " %" : "");
        PagesValue.Text = pages?.ToString("N0") ?? "—";
        PagesDetail.Text = "Графики и пики за 60 с";
        PagesPeak.Text = "Пик  " + PagesGraph.Update(now, pages);
        if (lastUpdate.IsRunning && lastUpdate.Elapsed.TotalSeconds > 3) DisplayProgress(null);
        if (!vm.Idle && vm.Clock.IsRunning) Read(false);
        vm.RefreshElapsed();
        if (!vm.Idle) UpdateNavigation();
    }
    void ShowTemperaturePeak()
    {
        var peak = capture == null ? lastPeak : capture.MaxCpuCelsius;
        TempPeak.Text = peak is double value ? $"Макс. {value:F1} °C" : "Макс. —";
        TempDetail.Text = capture != null ? "За текущий тест" :
            lastPeak.HasValue ? "За последний тест" :
            monitor.Polling ? Sensors.CpuTemperature(monitor.Latest)?.Name ?? "Опрос включён" :
            monitor.Status.Length > 0 ? monitor.Status : "Опрос выключен";
    }

    void ShowState(string text, bool warning = false)
    {
        Status.Text = text;
        Status.Foreground = warning ? Brushes.SandyBrown : (Brush)Resources["mint"];
    }
    void Choose(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Папка с TM5.exe и bin" };
        if (dialog.ShowDialog(this) != true) return;
        vm.Location = dialog.FolderName;
        vm.Refresh();
        Validate();
    }
    void Changed(object sender, RoutedEventArgs e) { if (ready) Validate(); }
    void Validate()
    {
        vm.Clock.Reset();
        UpdateNavigation();
        RefreshPlan();
        sessionComplete = false;
        reportedTotal = null;
        sequence = [];
        DrawSequence(null);
        Action.IsEnabled = false;
        try
        {
            if (string.IsNullOrEmpty(vm.Location)) throw new IOException("Выберите папку с TM5.exe.");
            Engine.Check(vm.Location, Profile.SelectedIndex);
            LoadSequence();
            int count = Engine.Profiles.Count(p => File.Exists(Path.Combine(vm.Location, "bin", p + ".cfg")));
            ConsoleBox.Text = $"TM5.exe и DLL проверены.\nНайдено профилей: {count} из {Engine.Profiles.Length}.\n\n{Profile.SelectedItem}\n\nТест завершится после окончания текущего цикла. Для запуска потребуются права администратора.";
            if (Profile.SelectedItem.ToString()!.StartsWith("Default")) ConsoleBox.Text += "\n\nВ профиле есть ссылки на отсутствующие секции тестов.";
            ShowState("Готов к запуску");
            Action.IsEnabled = true;
        }
        catch (Exception ex) { ShowState("Проверьте папку", true); ConsoleBox.Text = ex.Message; }
    }
    void Open(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(Engine.Folder(id)) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(ex.Message); }
    }
    void RequestStop()
    {
        if (stop == null) return;
        stopping = true;
        minimizePending = false;
        windows?.Show();
        stop.Set();
        Action.IsEnabled = false;
        ShowState("Остановка…", true);
    }
    Result Read(bool ended, int exit = 0)
    {
        Logs.IsEnabled = Directory.Exists(Engine.Folder(id));
        bool readable = true;
        try
        {
            if (journal.Update(Path.Combine(Engine.Folder(id), "Log.txt"), ended))
            {
                ConsoleBox.Text = journal.Display;
                ConsoleBox.ScrollToEnd();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            readable = false;
            if (ended) ConsoleBox.Text = "Журнал недоступен. Результат не подтверждён.";
        }
        var result = journal.Outcome(ended, stopping, File.Exists(Path.Combine(Engine.Folder(id), "Crash.log")));
        if (!readable && ended && result is Result.Passed or Result.Completed) result = Result.Unknown;
        if (observedErrors && result != Result.Fault) result = Result.Errors;
        if (ended && exit != 0)
        {
            if (exit != 3) Notify(Result.Fault);
            var message = exit switch
            {
                LaunchPlan.Refused => "Запас памяти изменился. Запуск отменён из-за риска 59942. Проверьте раздел «Память и защита».",
                HelperAccount.Mismatch => HelperAccount.Message,
                3 => "Запуск отменён или TM5 уже работает.",
                _ => "Проверьте файлы TM5 и права доступа. Код запуска " + exit
            };
            ConsoleBox.AppendText("\n" + message);
            ShowState("Сбой запуска", true);
            return exit == 3 ? Result.Unknown : Result.Fault;
        }
        Notify(result);
        if (result is Result.Completed or Result.Passed && !sessionComplete)
        {
            sessionComplete = true;
            DrawSequence(null, true);
        }
        if (stopping && !ended)
        {
            ShowState(capture?.Setup is { Reason: not GuardStop.None } guard ? "Стоп · " + guard.ReasonText :
                "Остановка… Проверьте окно TM5", true);
            return result;
        }
        if (ended && capture?.Setup is { Reason: not GuardStop.None } stopped)
        {
            ConsoleBox.AppendText("\nЗапрошена остановка. " + stopped.ReasonText);
            if (result == Result.Stopped) { ShowState("Стоп · " + stopped.ReasonText, true); return result; }
        }
        ShowState(result switch
        {
            Result.Completed => "Завершено",
            Result.Passed => "Пройдено",
            Result.Stopped => "Остановлено",
            Result.Errors => "Ошибки памяти",
            Result.Fault => "Ошибка TM5",
            Result.Running => "Идёт тест",
            Result.Waiting => "Ожидание TM5",
            _ => "Нет результата"
        }, result is Result.Errors or Result.Fault or Result.Unknown);
        return result;
    }
    async void Toggle(object sender, RoutedEventArgs e)
    {
        if (!vm.Idle) { RequestStop(); return; }
        if (Engine.Busy()) { MessageBox.Show("TM5 уже запущен. Закройте его перед новым тестом."); return; }
        var plan = ConfirmPlan();
        if (plan == null) return;
        var finalResult = Result.Unknown;
        bool saveRun = false;
        try
        {
            Engine.Check(vm.Location, Profile.SelectedIndex);
            Directory.CreateDirectory(Engine.Data);
            File.WriteAllText(settings + ".tmp", JsonSerializer.Serialize(new Preferences(Engine.SavePath(vm.Location), Profile.SelectedIndex, Duration.SelectedIndex, Mode.SelectedIndex,
                AutoMinimize.IsChecked == true, Sounds.IsChecked == true, options)));
            File.Move(settings + ".tmp", settings, true);
            id = Guid.NewGuid();
            reportedTotal = null;
            observedErrors = false;
            sessionComplete = false;
            alerts = new();
            windows = new WindowSignals(id);
            minimizePending = AutoMinimize.IsChecked == true;
            DisplayProgress(null);
            stop = new EventWaitHandle(false, EventResetMode.ManualReset, Engine.Signal(id));
            vm.Idle = false;
            stopping = false;
            UpdateNavigation();
            journal = new();
            TempGraph.ClearErrors();
            journal.Reset += () => capture?.Errors.ResetJournal();
            journal.Lines += lines =>
            {
                if (capture?.Setup is { Actual: null } setup && RunSetup.ActualMiB(lines) is int actual)
                {
                    capture.Setup = setup with { Actual = actual };
                    PlanButton.Content = $"TM5 · {actual} МиБ" + (setup.Limit > 0 ? $" · стоп {setup.Limit} °C" : "");
                }
                if (capture?.Errors.ReadLines(vm.Clock.Elapsed.TotalSeconds, lines) == true)
                {
                    observedErrors = true;
                    TempGraph.MarkError(uptime.Elapsed.TotalSeconds);
                }
            };
            ConsoleBox.Text = "Ожидание журнала TM5…";
            Logs.IsEnabled = false;
            ShowState("Запуск…");
            Action.Content = "■    Остановить";
            Action.Background = Brushes.LightSalmon;
            vm.Refresh();
            var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
            foreach (var arg in new[] { "--host", id.ToString("N"), Profile.SelectedIndex.ToString(), Engine.Minutes[Duration.SelectedIndex].ToString(), Mode.SelectedIndex == 0 ? "10" : "9", vm.Location, HelperAccount.Current, plan.Target.ToString(), plan.Threads.ToString() })
                info.ArgumentList.Add(arg);
            using var cancel = new CancellationTokenSource();
            var feed = ProgressFeed.Receive(id, DisplayProgress, cancel.Token);
            try
            {
                using var host = Process.Start(info)!;
                ShowOriginal.IsEnabled = true;
                vm.Clock.Restart();
                sessionTemperatureObserved = false;
                capture = new RunCapture(id, DateTimeOffset.UtcNow, Profile.SelectedItem!.ToString()!) { ComputerName = ComputerTitle.Text };
                capture.Setup = new RunSetup(plan.Target, plan.Threads, options.Limit);
                capture.Observe(0, null, vm.Measure() * 100);
                CheckGuard();
                checkpointWarning = false;
                checkpoint = new RunCheckpoint(Engine.Folder(id));
                checkpoint.Tick(capture, 0);
                ShowTemperaturePeak();
                await host.WaitForExitAsync();
                vm.Clock.Stop();
                saveRun = host.ExitCode is not (3 or LaunchPlan.Refused) && Directory.Exists(Engine.Folder(id));
                finalResult = Read(true, host.ExitCode);
            }
            finally
            {
                cancel.Cancel();
                await feed;
                DisplayProgress(null);
            }
        }
        catch (Exception ex)
        {
            if (ex is not Win32Exception { NativeErrorCode: 1223 })
                CrashLog.Write("TM5 / launch or communication", ex);
            ShowState("Запуск отменён", true);
            ConsoleBox.Text = ex.Message;
        }
        finally
        {
            vm.Clock.Stop();
            if (capture is { } recorded && checkpoint != null)
            {
                Action.IsEnabled = false;
                if (saveRun) lastPeak = recorded.MaxCpuCelsius;
                try
                {
                    await checkpoint.CompleteAsync(saveRun ? recorded.Finish(vm.Clock.Elapsed.TotalSeconds, finalResult) : null);
                    historyWindow?.Reload();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    ConsoleBox.AppendText("\nИсторию показаний сохранить не удалось: " + ex.Message);
                }
            }
            checkpoint = null;
            capture = null;
            ShowTemperaturePeak();
            ShowOriginal.IsEnabled = false;
            windows?.Dispose();
            windows = null;
            stop?.Dispose();
            stop = null;
            vm.Idle = true;
            UpdateNavigation();
            Action.IsEnabled = true;
            Action.Content = "▶    Начать тест";
            Action.Background = (Brush)Resources["mint"];
            vm.Refresh();
        }
    }
}
