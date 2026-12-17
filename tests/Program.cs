using Studio;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Diagnostics;
partial class Tests
{
    static void Check(bool value, string label)
    {
        if (!value) throw new Exception(label);
        Console.WriteLine("OK " + label);
    }
    static void CheckMemCore()
    {
        var historyRoot = Path.Combine("research", "memcore", Guid.NewGuid().ToString("N"));
        var source = new SensorMonitor(info =>
        {
            info.UseShellExecute = false;
            info.Verb = "";
            info.CreateNoWindow = true;
            return Process.Start(info)!;
        });
        var dialog = new MemCoreWindow(historyRoot, source);
        dialog.Show();
        dialog.UpdateLayout();
        Directory.CreateDirectory("research/memcore");
        Save(dialog, "research/memcore/window.png");
        var detection = new DetectionWindow();
        detection.Show();
        detection.Start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var deadline = Stopwatch.StartNew();
        while (!detection.Start.IsEnabled && deadline.Elapsed.TotalSeconds < 18)
        {
            detection.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            Thread.Sleep(10);
        }
        Check(detection.Summary.Text.Contains("150 из 150") && detection.Rows.Children.Count == 18 &&
            dialog.History.Items.Count == 0, "synthetic detection separate from RAM history");
        detection.UpdateLayout();
        Save(detection, "research/memcore/detection.png");
        detection.Close();
        var corner = dialog.RunButton.TranslatePoint(new Point(dialog.RunButton.ActualWidth,
            dialog.RunButton.ActualHeight), (FrameworkElement)dialog.Content);
        var viewport = (ScrollViewer)dialog.Content;
        Check(corner.X <= viewport.ExtentWidth && corner.Y <= viewport.ExtentHeight,
            "MemCore controls inside content");
        Check(dialog.Memory.SelectedItem.Equals(64) && dialog.Passes.SelectedItem.Equals(1)
            && dialog.Options.IsEnabled, "MemCore idle defaults");
        Check(dialog.Renew.IsChecked == false && dialog.Testing.Text == "0 МиБ"
            && dialog.Available.Text.Contains("МиБ") && dialog.Reserve.Text.Contains("МиБ"), "live memory panel");
        dialog.Preset.SelectedIndex = 1;
        Check(dialog.Memory.SelectedItem.Equals(512) && dialog.Passes.SelectedItem.Equals(3), "Standard preset");
        dialog.Preset.SelectedIndex = 2;
        Check(dialog.Memory.SelectedItem.Equals("Авто") && dialog.Passes.SelectedItem.Equals(10), "Extreme preset");
        dialog.Preset.SelectedIndex = 0;
        dialog.Memory.SelectedIndex = 0;
        Check(dialog.Preset.SelectedIndex == 3 && dialog.Passes.SelectedItem.Equals(1), "Quick and manual settings");
        dialog.Threads.SelectedIndex = 2;
        dialog.RunButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var watch = Stopwatch.StartNew();
        while (!dialog.Options.IsEnabled && watch.Elapsed < TimeSpan.FromSeconds(10))
        {
            dialog.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            Thread.Sleep(5);
        }
        Check(dialog.Bar.Value == 100 && dialog.Stage.Text == "Завершено" &&
            dialog.Options.IsEnabled, "MemCore 1 MiB " + dialog.Details.Text);
        Check(dialog.Speed.Text.Contains("МиБ/с") && dialog.Configuration.Text.Contains("3 пот.")
            && dialog.History.Items.Count == 1, "MemCore throughput and team");
        dialog.Passes.SelectedIndex = 19;
        dialog.RunButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        dialog.RunButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        watch.Restart();
        while (!dialog.Options.IsEnabled && watch.Elapsed < TimeSpan.FromSeconds(10))
        {
            dialog.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            Thread.Sleep(5);
        }
        Check(dialog.Stage.Text == "Остановлено" && dialog.Options.IsEnabled, "MemCore stop");
        File.WriteAllText(Path.Combine(historyRoot, "broken.json"), "{");
        var saved = new MemCoreHistory(historyRoot).Recent().ToList();
        Check(saved.Count == 2 && saved[0].Title == "Остановлено" && saved[1].Percent == 100,
            "MemCore persisted sessions and damaged file");
        Check(saved[1].Rates?.Length == 11 && saved[1].AlgorithmCount == 11 && saved[1].Heat?.All(x => x.Cpu == null) == true,
            "MemCore history rates without sensor");
        var current = saved[1];
        var metrics = current.Performance!;
        var old = current with { Started = current.Started.AddDays(-1), AlgorithmCount = 9,
            Performance = metrics with { Algorithms = metrics.Algorithms[..9] } };
        var comparison = new PerformanceWindow(current, [current, old]);
        comparison.Show();
        comparison.UpdateLayout();
        Check(comparison.Rows.Children.Count == 60 && comparison.Baseline.Items.Count == 0,
            "exclude nine-algorithm baseline");
        Save(comparison, "research/memcore/metrics11.png");
        comparison.Close();
        var oldView = new PerformanceWindow(old, [old]);
        oldView.Show();
        Check(oldView.Rows.Children.Count == 50, "legacy algorithm rows");
        oldView.Close();
        var diagnostic = MemCoreWindow.Finish(1, "mismatch 2 5 4096 F0 71 3", false);
        Check(diagnostic.Detail.Contains("поток 3") && diagnostic.Detail.Contains("0, 7") &&
            diagnostic.Detail.Contains("0x0000000000000081"), "MemCore XOR mask and bit positions");
        dialog.UpdateLayout();
        Save(dialog, "research/memcore/result.png");
        dialog.Width = 480;
        dialog.Height = 365;
        dialog.History.SelectedIndex = 1;
        dialog.UpdateLayout();
        var bottom = dialog.HistoryDetails.TranslatePoint(new Point(dialog.HistoryDetails.ActualWidth,
            dialog.HistoryDetails.ActualHeight), (FrameworkElement)viewport.Content);
        Check(bottom.X <= viewport.ExtentWidth && bottom.Y <= viewport.ExtentHeight &&
            dialog.HistoryDetails.Text.Contains("МиБ/с"), "MemCore compact history");
        var polling = source.ToggleAsync();
        void PumpUntil(Func<bool> done)
        {
            watch.Restart();
            while (!done() && watch.Elapsed < TimeSpan.FromSeconds(10))
            {
                dialog.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                Thread.Sleep(5);
            }
        }
        PumpUntil(() => source.Latest.Length > 0);
        dialog.Passes.SelectedIndex = 0;
        dialog.RunButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        PumpUntil(() => dialog.Options.IsEnabled);
        source.Stop();
        PumpUntil(() => polling.IsCompleted);
        Check(dialog.HeatLabel.Text.Contains("°C") &&
            new MemCoreHistory(historyRoot).Recent().First().Heat?.Any(x => x.Cpu >= 50) == true,
            "MemCore sensor pipe and saved CPU chart");
        File.WriteAllText(Path.Combine(historyRoot, "old.json"), "{\"Title\":\"alpha2\",\"Percent\":100}");
        Check(new MemCoreHistory(historyRoot).Recent().Any(x => x.Title == "alpha2" && x.Heat == null),
            "MemCore alpha.2 compatibility");
        dialog.Renew.IsChecked = true;
        Check(dialog.Passes.SelectedIndex == 1, "renewal requires two passes");
        dialog.RunButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        PumpUntil(() => dialog.Options.IsEnabled);
        var renewed = new MemCoreHistory(historyRoot).Recent().MaxBy(x => x.Started)!;
        Check(renewed is { Buffers: [{ Pass: 1, MiB: 1 }, { Pass: 2, MiB: 1 }],
            Performance.Renewed: true, Percent: 100 } && dialog.Testing.Text == "0 МиБ" &&
            !renewed.Performance.Comparable(metrics), "renewed session and metrics isolation");
        dialog.Passes.SelectedIndex = 0;
        Check(dialog.Renew.IsChecked == false, "single pass disables renewal");

        dialog.ErrorLimit.Text = "0";
        dialog.RunButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(dialog.Options.IsEnabled && dialog.Stage.Text.Contains("1000"), "invalid error limit");
        dialog.ErrorLimit.Text = "7";
        dialog.Continuous.IsChecked = true;
        Check(!dialog.Renew.IsEnabled && !dialog.Awe.IsEnabled && !dialog.Passes.IsEnabled, "continuous constraints");
        dialog.RunButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        try
        {
            PumpUntil(() => dialog.Stage.Text.StartsWith("До остановки · проход ") &&
                dialog.Stage.Text != "До остановки · проход 1");
        }
        finally { if (!dialog.Options.IsEnabled) dialog.RunButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
        PumpUntil(() => dialog.Options.IsEnabled);
        var loop = new MemCoreHistory(historyRoot).Recent().MaxBy(x => x.Started)!;
        Check(loop is { Continuous: true, ErrorLimit: 7, Passes: >= 1, Performance: null, Title: "Остановлено" }
            && dialog.Testing.Text == "0 МиБ", "continuous stop, memory release and saved history");
        dialog.Continuous.IsChecked = false;

        dialog.Preset.SelectedIndex = 7;
        dialog.Memory.SelectedItem = 1;
        dialog.Passes.SelectedItem = 1;
        dialog.Threads.SelectedItem = 1;
        dialog.RunButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(dialog.Options.IsEnabled && dialog.Stage.Text.Contains("Cross Check"), "reject one-thread cross check");
        dialog.Threads.SelectedItem = 3;
        dialog.RunButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        PumpUntil(() => dialog.Options.IsEnabled);
        var multi = new MemCoreHistory(historyRoot).Recent().MaxBy(x => x.Started)!;
        Check(multi.Selection == TestPlan.Preset(7) && multi.Performance is { Valid: true } &&
            multi.Statistics is [{ Kind: 13, VerifiedBytes: 2097152 }, { Kind: 14, VerifiedBytes: 1048576 },
                { Kind: 15, VerifiedBytes: 1048576 }, { Kind: 16, VerifiedBytes: 1048576 }],
            "selected plan and verified volumes in history");
        var details = new ErrorAnalysisWindow(multi);
        details.Show();
        details.Pages.SelectedIndex = 4;
        details.UpdateLayout();
        Check(details.StatsRows.Children.Count == 30, "per-algorithm statistics table");
        Save(details, "research/memcore/stats-test.png");
        details.Close();

        dialog.Preset.SelectedIndex = 6;
        dialog.Memory.SelectedItem = 1;
        dialog.RunButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        PumpUntil(() => dialog.Details.Text.Contains("осталось") || dialog.Options.IsEnabled);
        bool waiting = dialog.Details.Text.Contains("осталось");
        if (!dialog.Options.IsEnabled) dialog.RunButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        PumpUntil(() => dialog.Options.IsEnabled);
        Check(waiting && dialog.Stage.Text == "Остановлено" && dialog.Testing.Text == "0 МиБ" &&
            watch.Elapsed.TotalSeconds < 5, "stop Bit Fade during idle");

        var builder = new PlanWindow(Path.Combine(historyRoot, "Profiles"), new(TestPlan.FullMask));
        builder.Show();
        builder.UpdateLayout();
        Check(builder.Choices.Children.Count == 18 && builder.Summary.Text.Contains("18 из 18"), "all plan choices");
        Save(builder, "research/memcore/builder-example.png");
        builder.ProfileName.Text = "Полный";
        builder.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(builder.Saved.Items.Count == 1, "save named plan in builder");
        builder.Close();
        dialog.Dispatcher.BeginInvoke(new Action(() =>
        {
            var picker = Application.Current.Windows.OfType<PlanWindow>().Single();
            picker.Saved.SelectedIndex = 0;
            picker.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }));
        dialog.Preset.SelectedIndex = 8;
        Check(dialog.PlanLabel.Text.Contains("18 из 18") && dialog.Preset.SelectedIndex == 8,
            "custom preset loads named plan");

        // Keep real hardware and live counters out of the documentation screenshot.
        var previewFolder = Path.Combine(historyRoot, "preview");
        new MemCoreHistory(previewFolder).Save(new MemCoreEntry(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), 800,
            "4", 8, "4 МиБ", "", 75, "Автоостановка", "Пример", "AWE",
            Coverage: new PhysicalCoverage(4096, 16128L * 1048576, 1024, [1024, 1200, 1262, 1342, 1342, 1342]),
            StopAfter: 2, AutoStopped: true));
        var preview = new MemCoreWindow(previewFolder);
        preview.Show();
        preview.Renew.IsChecked = true;
        preview.Memory.SelectedItem = 1024;
        preview.Awe.IsChecked = true;
        preview.Passes.SelectedItem = 8;
        preview.StopAfter.SelectedIndex = 2;
        preview.Installed.Text = "Пример   ·   установлено 16 384 МиБ   ·   Windows 16 128 МиБ   ·   аппаратный резерв ≈ 256 МиБ";
        preview.Used.Text = "8 192 МиБ";
        preview.Available.Text = "7 936 МиБ";
        preview.Reserve.Text = "1 984 МиБ";
        preview.Capacity.Text = AweBudget.Calculate(new(16128, 7936, 12288), 1024, 8, 4096).Describe(1024);
        Check(preview.GrowthBars.Children.Count == 5 && preview.GrowthDetail.Text.Contains("2 из 2"),
            "growth plot with mixed gains and repeats");
        preview.UpdateLayout();
        Save(preview, "research/memcore/window-example.png");
        var fault = BufferFault.Parse("mismatch 2 6 1740800 FF 00 1 3", 2, 4);
        var demoTime = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var sample = DiagnosticExample();
        var reportWindow = new ErrorAnalysisWindow(sample);
        reportWindow.Show();
        reportWindow.Pages.SelectedIndex = 1;
        reportWindow.UpdateLayout();
        Check(reportWindow.Cells.Children.Count == 64 && reportWindow.Bits.Children.Count == 64 &&
            reportWindow.Region.Text.Contains("Ошибок 5") && reportWindow.Timeline.Text.Contains("87 / 100"),
            "analysis heatmap, bit chart and timeline");
        Save(reportWindow, "research/memcore/analysis-example.png");
        ((Button)reportWindow.Cells.Children[63]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(reportWindow.Region.Text.Contains("№ 64"), "select error region");
        reportWindow.Pages.SelectedIndex = 2;
        reportWindow.UpdateLayout();
        Save(reportWindow, "research/memcore/bits-example.png");
        reportWindow.Pages.SelectedIndex = 0;
        reportWindow.UpdateLayout();
        Save(reportWindow, "research/memcore/report-example.png");
        reportWindow.Close();
        var faultView = new MemoryMapWindow(new MemCoreEntry(demoTime, 0,
            "4", 3, "4 МиБ", "", 38, "Искусственное несовпадение", "", Fault: fault));
        faultView.Show();
        faultView.UpdateLayout();
        Check(faultView.Tiles.Children.Count == 128 && faultView.Inspector.Text.Contains("Ошибка") &&
            faultView.CoverageBar.Visibility == Visibility.Collapsed, "error marker and unknown cells");
        Save(faultView, "research/memcore/map-error.png");
        faultView.Close();
        int[] mixed = Enumerable.Range(0, 128).Select(i => ((i / 9) % 4) switch
        {
            0 => 8, 1 => 0, 2 => i % 7 + 1, _ => 8
        }).ToArray();
        var example = new PhysicalCoverage(4096, 8192L * 1048576, 1024,
            [1024, 1024 + mixed.Sum()], [Enumerable.Repeat(8, 128).ToArray(), mixed]);
        var mapView = new MemoryMapWindow(new MemCoreEntry(demoTime, 800,
            "4", 2, "4 МиБ", "", 100, "Пример", "", "AWE · учебные данные", Coverage: example));
        mapView.Show();
        mapView.UpdateLayout();
        Check(mapView.Tiles.Children.Count == 128 && mapView.Pass.SelectedIndex == 1, "mixed map displays all cells");
        Save(mapView, "research/memcore/map-example.png");
        mapView.Width = 560;
        mapView.Height = 420;
        mapView.UpdateLayout();
        var mapScroll = (ScrollViewer)mapView.Content;
        var lastCell = mapView.Tiles.TranslatePoint(new Point(mapView.Tiles.ActualWidth,
            mapView.Tiles.ActualHeight), (FrameworkElement)mapScroll.Content);
        Check(lastCell.X <= mapScroll.ExtentWidth && lastCell.Y <= mapScroll.ExtentHeight, "small map fits scroll area");
        mapView.Close();
        preview.Width = 480;
        preview.Height = 365;
        preview.UpdateLayout();
        var compact = (ScrollViewer)preview.Content;
        var edge = preview.HistoryDetails.TranslatePoint(new Point(preview.HistoryDetails.ActualWidth,
            preview.HistoryDetails.ActualHeight), (FrameworkElement)compact.Content);
        Check(edge.X <= compact.ExtentWidth && edge.Y <= compact.ExtentHeight &&
            preview.GrowthBars.ActualWidth > 0, "compact AWE history and plot accessible");
        preview.Close();
        dialog.Close();
    }

    [STAThread]
    static void Main(string[] args)
    {
        if (args is ["--checkpoint-stub", var folder])
        {
            var id = Guid.Parse(Path.GetFileName(folder));
            var capture = new RunCapture(id, DateTimeOffset.UtcNow, "Interrupted");
            capture.Observe(0, 76, 80);
            capture.Errors.Observe(0, new TestProgress(1, 1, 1, 2, 10), [4]);
            var checkpoint = new RunCheckpoint(folder);
            checkpoint.Tick(capture, 0);
            checkpoint.PendingWrite.GetAwaiter().GetResult();
            if (checkpoint.Error != null) throw new IOException(checkpoint.Error);
            Environment.Exit(0); // No final save, the OS releases the marker.
        }
        if (args is ["--sensors", var pipe, _])
        {
            FakeSensors(Guid.Parse(pipe));
            return;
        }
        var app = new Application();
        if (args is ["--dispatcher-probe"])
        {
            ProbeDispatcher(app);
            return;
        }
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        if (args.Contains("--portable-check"))
        {
            Check(Engine.Portable && Engine.Data == Path.Combine(AppContext.BaseDirectory, "Data"), "portable data");
            var path = Engine.Locate()!;
            Check(Engine.SavePath(path) == "TM5" && Engine.RestorePath("TM5") == path, "relative TM5 folder");
            Engine.Check(path, 0);
            Check(Engine.RestorePath("missing") == path, "moved fallback");
            var scratch = Path.Combine(Engine.Data, "Check-" + Guid.NewGuid().ToString("N"));
            try
            {
                var portable = new ComputerProfile(scratch, "demo");
                portable.Save("Portable test");
                Check(portable.Read() == "Portable test" && Directory.Exists(Path.Combine(scratch, "Computers")),
                    "portable computer alias");
            }
            finally { if (Directory.Exists(scratch)) Directory.Delete(scratch, true); }
            return;
        }
        if (args.Contains("--stub"))
        {
            StubWindow(app);
            return;
        }
        if (args.Contains("--memcore-smoke"))
        {
            CheckMemCore();
            return;
        }
        if (args is ["--awe-smoke"])
        {
            CheckAweWindow();
            return;
        }
        CheckSweepParser();
        if (args.Contains("--sweep-smoke"))
        {
            CheckSweepWindow();
            return;
        }
        CheckCrashReports();
        CheckMemCorePlan();
        if (args.Contains("--benchmark-smoke"))
        {
            CheckBenchmarkWindow();
            return;
        }
        CheckBenchmark();
        CheckPlans();
        CheckProfiles();
        if (args.Contains("--overview-preview"))
        {
            PreviewOverview();
            return;
        }
        if (args.Contains("--layout-only"))
        {
            var layout = new MainWindow();
            layout.Show();
            layout.UpdateLayout();
            CheckLayout(layout, true);
            layout.Close();
            return;
        }
        var defaults = System.Text.Json.JsonSerializer.Deserialize<Preferences>("{}")!;
        Check(defaults.AutoMinimize && defaults.Sounds, "old preferences");
        var alerts = new SessionAlerts();
        Check(alerts.Observe(Result.Running, false) == Cue.None && alerts.Observe(Result.Errors, false) == Cue.Error &&
            alerts.Observe(Result.Errors, false) == Cue.None && alerts.Observe(Result.Passed, false) == Cue.None, "single error cue");
        alerts = new SessionAlerts();
        Check(alerts.Observe(Result.Stopped, true) == Cue.None && alerts.Observe(Result.Completed, true) == Cue.None, "manual stop is silent");
        Check(alerts.Observe(Result.Completed, false) == Cue.Finished && alerts.Observe(Result.Passed, false) == Cue.None, "single finish cue");
        Check(Journal.Read("0:11:23  Testing completed", false) == Result.Completed &&
            Journal.Read("0:11:23  Тестирование закончено", true) == Result.Completed, "localized completion without assumed success");
        Check(Cycle.Sequence(["Test Sequence=2, 1,2,0"]).SequenceEqual(new[] { 2, 1, 2, 0 }) &&
            Cycle.Sequence(["Test Sequence=16"]).Length == 0, "CFG order and range");
        Check(Cycle.Finished(TestProgress.Parse("1", "0 / 28", "0", "0:00:00")) == 0 &&
            Cycle.Finished(TestProgress.Parse("1", "28 / 28", "0", "0:00:00")) == 27 && Cycle.Finished(null) == null, "no premature 100%");
        Check(new SessionAlerts().Observe(Result.Unknown, false) == Cue.None, "unknown exit is silent");
        var faultAlerts = new SessionAlerts();
        Check(faultAlerts.Observe(Result.Fault, false) == Cue.Error && faultAlerts.Observe(Result.Fault, false) == Cue.None, "single fault notification");
        Check(Cycle.Finished(TestProgress.Parse("2", "1 / 28", "0", "0:00:00")) == 0 &&
            Cycle.Finished(TestProgress.Parse("2", "15 / 28", "0", "0:00:00")) == 14, "cycle reset and midpoint");
        var initial = TestProgress.Parse("1", "0 / 28", "0", "0:01:00");
        Check(initial == new TestProgress(1, 0, 28, 0, 60), "TM5 initialization");
        var sampleProgress = TestProgress.Parse("2", " 12 / 32 ", "3", "12:00:01");
        Check(sampleProgress.Position == "12 / 32" && sampleProgress.Remaining == "12:00:01" &&
            sampleProgress.Errors == 3 && sampleProgress.Cycle == 2, "step, cycle, errors and remaining");
        Check(TestProgress.Parse("", "29/28", "unknown", "0:60:00") ==
            new TestProgress(null, null, null, null, null), "invalid fields");
        Check(TestProgress.Parse("1", "1/28", "", "0:00:00").Remaining == "0:00:00", "minimum reached");
        Check(TestProgress.Parse("1", "2 / 28", "", "wrong") == new TestProgress(1, 2, 28, null, null), "partial snapshot");
        Check(TestProgress.Parse("-1", "3 / 0", "-1", "0:00:60") == new TestProgress(null, null, null, null, null), "negative and invalid values");
        Check(Task.Run(async () =>
        {
            using var timeout = new CancellationTokenSource(5000);
            var id = Guid.NewGuid();
            var snapshots = new List<TestProgress?>();
            var feed = ProgressFeed.Receive(id, snapshots.Add, timeout.Token);
            using (var pipe = new System.IO.Pipes.NamedPipeClientStream(".", "TM5Studio.Progress." + id.ToString("N"), System.IO.Pipes.PipeDirection.Out))
            {
                await pipe.ConnectAsync(timeout.Token);
                using var writer = new StreamWriter(pipe);
                await writer.WriteLineAsync(System.Text.Json.JsonSerializer.Serialize(sampleProgress));
            }
            await feed;
            return snapshots.Count == 2 && snapshots[0] == sampleProgress && snapshots[1] == null;
        }).GetAwaiter().GetResult(), "progress pipe clears on disconnect");
        Check(Journal.Read("", true) == Result.Unknown, "empty");
        Check(Journal.Read("0:00:00  Testing 1152 MB x 1", false) == Result.Running, "running");
        Check(Journal.Read("Тестирование прервано другим приложением", true) == Result.Stopped, "stop ru");
        Check(Journal.Read("An error 59942 occurred in the program\nTesting stopped", true) == Result.Fault, "59942");
        Check(Journal.Read("Error in test 1\nTesting stopped", true) == Result.Errors, "error");
        Check(Journal.Read("0:00:01  Testing completed in 1, no errors.", true) == Result.Passed, "explicit completion");
        Check(Journal.Read("0:00:01  Testing completed in 1, no errors.", true, true) == Result.Stopped, "stop overrides success");
        var source = Engine.Locate();
        if (source != null)
        {
            for (int i = 0; i < Engine.Profiles.Length; i++) Engine.Check(source, i);
            Check(Engine.Profiles.Length == 9, "profiles");
            Check(Engine.Profiles.All(name => Cycle.Sequence(File.ReadLines(Path.Combine(source, "bin", name + ".cfg"))).Length is >= 1 and <= 32), "read all CFG sequences");
            foreach (var sample in new[] { ("1797256193756359300", Result.Stopped), ("1797256144271443800", Result.Fault) })
            {
                var path = Path.Combine(source, "../runtime", sample.Item1, "Log.txt");
                if (File.Exists(path)) Check(Journal.Read(File.ReadAllText(path), true) == sample.Item2, sample.Item1);
            }
        }
        CheckCompatibility();
        using var stub = Process.Start(Environment.ProcessPath!, "--stub")!;
        using var stop = new ManualResetEvent(false);
        try
        {
            var watch = Task.Run(() => Engine.Watch(stub, stop));
            Check(SpinWait.SpinUntil(() => Tm5Window.Read(stub) == new TestProgress(2, 12, 32, 3, 61),
                10000), "native Static fields in another process");
            Check(!stub.HasExited, "stub alive");
            stop.Set();
            Check(watch.Wait(10000) && stub.ExitCode == 0, "graceful retry after refused close");
        }
        finally { if (!stub.HasExited) stub.Kill(); }
        var history = new History();
        history.Add(0, 95);
        history.Add(5, 55);
        history.Add(60, null);
        Check(history.Peak == 95, "60 second boundary");
        history.Add(61, 0);
        Check(history.Peak == 55 && history.Points.Count() == 2, "expired peak and zero");
        history.Add(122, null);
        Check(history.Peak == null, "missing data is not zero");
        Check(Hardware.Kind(24) == "DDR3" && Hardware.Kind(26) == "DDR4" && Hardware.Kind(34) == "DDR5" && Hardware.Kind(0) == "—", "memory types");
        var window = new MainWindow();
        window.Show();
        window.UpdateLayout();
        CheckLayout(window, false);
        CheckRename();
        CheckRunHistory();
        Check(MemCoreWindow.Finish(0, "passed", false).Title == "Сбой движка" &&
            MemCoreWindow.Finish(0, "", true).Title == "Сбой движка" &&
            MemCoreWindow.Finish(1, "passed", true).Title == "Сбой движка", "MemCore incomplete session");
        Check(MemCoreWindow.Finish(1, "mismatch 2 1 136 ABC ABD", false).Detail.Contains("0xABD") &&
            MemCoreWindow.Finish(2, "stopped", false).Title == "Остановлено" &&
            MemCoreWindow.Finish(3, "memory", false).Title == "Недостаточно памяти", "MemCore results");
        CheckDiagnostics(args.Contains("--history-preview"));
        CheckRecovery();
        CheckBackground();
        if (args.Contains("--live"))
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            int seconds = 0;
            timer.Tick += (_, _) =>
            {
                seconds++;
                if (seconds % 10 == 0 || seconds == 4)
                    Console.WriteLine($"{seconds} s: CPU {((TextBlock)window.FindName("CpuValue")).Text}, Pages {((TextBlock)window.FindName("PagesValue")).Text}, {((TextBlock)window.FindName("CpuDetail")).Text}");
                if (seconds >= 63) { timer.Stop(); frame.Continue = false; }
            };
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            foreach (var name in new[] { "CpuGraph", "PagesGraph", "RamGraph" }) Check(((Trend)window.FindName(name)).HasData, name);
            var info = Hardware.Load();
            Console.WriteLine(info);
            foreach (var module in info.Modules) Console.WriteLine(module);
            var details = new HardwareWindow(info);
            details.Show();
            details.UpdateLayout();
            Save(details, "hardware.png");
            details.Close();
        }
        var sensors = new SensorWindow();
        double? cpu = null;
        sensors.Package += value => cpu = value;
        sensors.Show();
        sensors.UpdateRows([new Reading("cpu", "Test", "CPU Package", "°C", 42)]);
        Check(cpu == 42, "CPU package arrives as numeric sample");
        sensors.UpdateRows([]);
        Check(cpu == null, "missing sensor cleared");
        sensors.Close();
        if (args.Contains("--sensor-preview"))
        {
            var viewer = new SensorWindow();
            viewer.Show();
            foreach (var path in args.SkipWhile(x => x != "--sensor-preview").Skip(1))
                viewer.UpdateRows(System.Text.Json.JsonSerializer.Deserialize<Reading[]>(File.ReadAllText(path))!);
            viewer.UpdateLayout();
            Save(viewer, "sensor-preview.png");
            viewer.Close();
        }
        Save(window, "preview.png");
        Check(((Button)window.FindName("Action")).IsEnabled == (source != null) && ((Dashboard)window.DataContext).Free != "—", "dashboard ready");
        var temperatureGraph = (Trend)window.FindName("TempGraph");
        temperatureGraph.Update(1, 42);
        temperatureGraph.Update(2, 44);
        Check(temperatureGraph.IsVisible && temperatureGraph.HasData, "main window temperature chart");
        window.Close();
    }
    static void CheckRecovery()
    {
        var root = Path.Combine(Path.GetTempPath(), "TM5Studio-Recovery-" + Guid.NewGuid().ToString("N"));
        var id = Guid.NewGuid();
        var folder = Path.Combine(root, id.ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var capture = new RunCapture(id, DateTimeOffset.UtcNow, "Demo");
            for (var i = 0; i <= 8000; i++)
                capture.Observe(i, i == 1 ? 90 : i == 3 ? 32 : 50, i == 5 ? 99 : i == 7 ? 1 : 60);
            var run = capture.Finish(8001, Result.Stopped);
            Check(run.Samples.Length <= RunCapture.SampleLimit &&
                run.Samples.Max(p => p.CpuCelsius) == 90 && run.Samples.Min(p => p.CpuCelsius) == 32 &&
                run.Samples.Max(p => p.RamPercent) == 99 && run.Samples.Min(p => p.RamPercent) == 1,
                "independent CPU and RAM extrema remain on chart");
            for (int i = 1; i <= 14400; i++)
                capture.Observe(8000 + i / 2d, 40 + i % 33, 50 + i % 47);
            var longRun = capture.Finish(15200, Result.Completed);
            Check(longRun.SampleIntervalSeconds <= 64 && longRun.Samples.Length <= RunCapture.SampleLimit &&
                longRun.Samples.Any(p => p.Second == 1 && p.CpuCelsius == 90) &&
                longRun.Samples[^1].Second == 15200, "repeated compaction keeps timeline resolution");
            var checkpoints = new RunCheckpoint(folder);
            var shortRun = new RunCapture(id, DateTimeOffset.UtcNow, "Demo");
            shortRun.Observe(0, 50, 80);
            foreach (int time in new[] { 0, 29, 30 })
            {
                checkpoints.Tick(shortRun, time);
                checkpoints.PendingWrite.GetAwaiter().GetResult();
                var json = File.ReadAllText(Path.Combine(folder, "telemetry.pending.json"));
                Check(System.Text.Json.JsonSerializer.Deserialize<RunRecord>(json)!.DurationSeconds == (time < 30 ? 0 : 30)
                    && RunHistory.Load(root).Count == 0, "active checkpoint hidden at " + time);
            }
            checkpoints.CompleteAsync(shortRun.Finish(31, Result.Stopped)).GetAwaiter().GetResult();
            Check(RunHistory.Load(root).Single().Result == Result.Stopped &&
                !File.Exists(Path.Combine(folder, "telemetry.pending.json")), "normal stop replaces checkpoint");
            var other = Path.Combine(root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(other);
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("--checkpoint-stub");
            start.ArgumentList.Add(other);
            using var child = Process.Start(start)!;
            Check(child.WaitForExit(15000) && child.ExitCode == 0 &&
                RunHistory.Load(root).Any(r => r.Result == Result.Interrupted && r.MaxCpuCelsius == 76 && r.Diagnostics?.Counter == 2),
                "recover checkpoint after writer process exits");
            foreach (var bad in new[] { run with { MaxCpuCelsius = -20 }, run with { MaxRamPercent = 101 },
                run with { DurationSeconds = -1 }, run with { Result = (Result)999 },
                run with { Samples = [new(2, 40, 50), new(1, 41, 52)] },
                run with { Samples = [new(1, 100, 50)] } })
            {
                RunHistory.Save(folder, bad);
                Check(RunHistory.Load(root).Single().Result == Result.Interrupted, "invalid telemetry skipped");
            }
            RunHistory.Save(folder, run);
            var file = Path.Combine(folder, "telemetry.json");
            File.WriteAllText(file, File.ReadAllText(file).Replace("\"DurationSeconds\":8001", "\"DurationSeconds\":1e500"));
            Check(RunHistory.Load(root).Count == 1, "reject infinite duration");
        }
        finally { Directory.Delete(root, true); }
    }

    static void CheckRunHistory()
    {
        var root = Path.Combine(Path.GetTempPath(), "TM5Studio-History-" + Guid.NewGuid().ToString("N"));
        var id = Guid.NewGuid();
        var start = DateTimeOffset.UtcNow;
        var capture = new RunCapture(id, start, "Demo");
        capture.Observe(0, null, 0);
        capture.Observe(1, 73.2, 87.6);
        capture.ObserveTemperature(82.5);
        capture.Observe(2, double.NaN, 140);
        for (int i = 3; i <= 8000; i++) capture.Observe(i, 54, 60);
        var run = capture.Finish(8001, Result.Stopped);
        Check(run.MaxCpuCelsius == 82.5 && run.MaxRamPercent == 87.6, "session peaks survive long test and invalid samples");
        Check(run.Samples.Length <= RunCapture.SampleLimit && run.SampleIntervalSeconds >= 2 &&
            run.Samples[0] == new RunPoint(0, null, 0) && run.Samples[^1].Second >= 7994, "bounded timeline retains start and latest data");
        var missing = new RunCapture(Guid.NewGuid(), start.AddMinutes(-1), "No sensors");
        missing.Observe(0, null, 0);
        missing.Observe(1, 151, -1);
        var missingRun = missing.Finish(2, Result.Passed);
        Check(missingRun.MaxCpuCelsius == null && missingRun.MaxRamPercent == 0 &&
            missingRun.Samples[1] == new RunPoint(1, null, null), "missing sensor is not zero");
        try
        {
            RunHistory.Save(Path.Combine(root, id.ToString("N")), run);
            RunHistory.Save(Path.Combine(root, missingRun.Id.ToString("N")), missingRun);
            var unreadable = Path.Combine(root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(unreadable);
            File.WriteAllText(Path.Combine(unreadable, "telemetry.json"), "{truncated");
            Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N")));
            var saved = RunHistory.Load(root);
            Check(saved.Count == 2 && saved[0].Id == id && saved[0].Result == Result.Stopped &&
                saved[0].MaxCpuCelsius == 82.5 && saved[0].Samples.SequenceEqual(run.Samples),
                "history round trip, ordering, legacy and corrupt run directories");
            var viewer = new RunHistoryWindow(root);
            viewer.Show();
            viewer.Reload();
            var operation = viewer.Loading;
            var frame = new System.Windows.Threading.DispatcherFrame();
            operation.ContinueWith(_ => viewer.Dispatcher.BeginInvoke(() => frame.Continue = false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            operation.GetAwaiter().GetResult();
            viewer.UpdateLayout();
            Check(((ListBox)viewer.FindName("Runs")).Items.Count == 2 &&
                ((RunChart)viewer.FindName("CpuChart")).IsVisible &&
                ((TextBlock)viewer.FindName("CpuTitle")).Text.Contains("82"), "history UI draws selected run");
            ((ListBox)viewer.FindName("Runs")).SelectedIndex = 1;
            Check(((TextBlock)viewer.FindName("CpuTitle")).Text.Contains("нет данных"), "history UI missing sensor");
            viewer.Close();
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    static void Save(Window window, string filename)
    {
        var panel = (FrameworkElement)window.Content;
        var bmp = new RenderTargetBitmap((int)panel.ActualWidth, (int)panel.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(panel);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var file = File.Create(filename);
        encoder.Save(file);
    }
}
