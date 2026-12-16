using Studio;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

partial class Tests
{
    static void CheckBenchmark()
    {
        Check(MemCoreBenchmark.Schedule(1).SequenceEqual(new[] { 1, 1, 1 }) &&
            MemCoreBenchmark.Schedule(6).Distinct().SequenceEqual(new[] { 1, 2, 4, 6 }) &&
            MemCoreBenchmark.Schedule(64).Max() == 16, "benchmark thread limits");
        var metrics = new MemCoreMetrics(2);
        for (int p = 1; p <= 2; p++)
        for (int i = 0; i < 11; i++)
            metrics.Add(["metric", p.ToString(), i.ToString(), "100", "40", "50", "1000"]);
        var result = metrics.Finish(64, 1, "SSE2")!;
        Check(result.Total == 1100 && result.Summary.Write == 1600 && result.Summary.Verify == 1280,
            "per-pass timing excludes mixed phases from rates");
        var legacy = result with { Algorithms = result.Algorithms[..9] };
        Check(legacy.Valid && legacy.Comparable(legacy) && !legacy.Comparable(result), "legacy performance isolated");
        metrics.Add(["metric", "3", "0", "100", "40", "50", "1000"]);
        Check(metrics.Finish(64, 1, "SSE2") == null && new MemCoreMetrics(1).Finish(64, 1, "SSE2") == null,
            "duplicate and missing metrics rejected");
        MemCorePerformance Sample(int n, int ms) => new(64, n, "SSE2",
            Enumerable.Repeat(new AlgorithmRate(ms, 20, 20), 11).ToArray());
        var choice = MemCoreBenchmark.Select([Sample(1, 200), Sample(1, 205), Sample(1, 40),
            Sample(2, 102), Sample(2, 450), Sample(2, 101), Sample(4, 99), Sample(4, 100), Sample(4, 103)]);
        Check(choice.Threads == 2 && choice.Teams?.Length == 3 && choice.Total == 1122, "median and 3 percent tie");
        Check(!result.Comparable(choice) && !result.Comparable(result with { MiB = 128 }) &&
            result.Comparable(result with { Threads = 2 }), "benchmark comparison boundaries");
    }

    static void CheckBenchmarkWindow()
    {
        var folder = Path.Combine("research", "memcore", Guid.NewGuid().ToString("N"));
        var dialog = new MemCoreWindow(folder);
        dialog.Show();
        void Run(Button button, bool stop = false)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (stop) dialog.RunButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var time = Stopwatch.StartNew();
            while (!dialog.Options.IsEnabled && time.Elapsed.TotalSeconds < 45)
            {
                dialog.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                Thread.Sleep(5);
            }
            Check(dialog.Options.IsEnabled && dialog.Stage.Text == (stop ? "Остановлено" : "Завершено"),
                "benchmark " + dialog.Stage.Text + " " + dialog.Details.Text);
        }
        Run(dialog.BenchmarkButton, true);
        Check(dialog.History.Items.Count == 1 && !dialog.CompareButton.IsEnabled, "no recommendation after stop");
        Run(dialog.BenchmarkButton);
        dialog.UpdateLayout();
        Save(dialog, "research/memcore/benchmark.png");
        Check(dialog.Threads.SelectedItem.Equals("Авто") && dialog.CompareButton.IsEnabled, "automatic thread choice");
        Run(dialog.BenchmarkButton);
        var items = new MemCoreHistory(folder).Recent().ToArray();
        Check(items.Length == 3 && items[0].Performance?.Teams?.Length == MemCoreBenchmark.Schedule(Environment.ProcessorCount).Length / 3,
            "one result per series");
        var comparison = new PerformanceWindow(items[0], items);
        comparison.Show();
        comparison.UpdateLayout();
        Save(comparison, "research/memcore/metrics.png");
        Check(comparison.Baseline.Items.Count == 1 && comparison.Rows.Children.Count == 60 &&
            comparison.Difference.Text.Contains("%"), "benchmark baseline and eleven algorithms");
        comparison.Close();
        dialog.Memory.SelectedIndex = 0;
        Run(dialog.RunButton);
        var latest = new MemCoreHistory(folder).Recent().First();
        Check(dialog.History.Items.Count == 4 && latest.Performance?.Threads == items[0].Performance?.Threads &&
            latest.Performance?.MiB == 1, "recommendation used on manual volume");
        var fresh = new MemCoreWindow(folder);
        fresh.Show();
        dialog.Close();
        dialog = fresh;
        dialog.Memory.SelectedIndex = 0;
        dialog.Threads.SelectedItem = "Авто";
        Run(dialog.RunButton);
        var calibrated = new MemCoreHistory(folder).Recent().ToArray();
        Check(calibrated.Length == 6 && calibrated[1].Performance?.Teams != null &&
            calibrated[0].Performance?.MiB == 1 && calibrated[0].Performance?.Threads == calibrated[1].Performance?.Threads,
            "new window recalibrates before requested test");
        dialog.Close();
    }
}
