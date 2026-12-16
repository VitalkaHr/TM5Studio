using Studio;
using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

partial class Tests
{
    static void CheckSweepParser()
    {
        string[] report = ["CPU-Z TXT Report", "Chipset", "CAS# latency (CL)\t11.0", "RAS# to CAS# delay (tRCD) 12",
            "RAS# Precharge (tRP) 13", "Cycle Time (tRAS) 28", "Memory SPD", "Cycle Time (tRAS) 42"];
        var timings = RamTimings.Parse(report);
        Check(timings == new RamTimings(11, 12, 13, 28) && RamTimings.Parse(report.Where(x => !x.EndsWith("28"))) == null
            && RamTimings.Parse(report.Skip(1)) == null, "CPU-Z timings exclude SPD and incomplete reports");
        var multi = new MemorySweep(1, 3, timings);
        multi.Accept("sweep 10000000 1 32 256 6144 3 5");
        for (int i = 0; i < 9; i++)
            multi.Accept($"point {4 << i} 524288 262144 268435456 40000 80000 160000 5");
        multi.Accept("done");
        Check(multi.Complete && multi.Samples[0] == new SweepPoint(4, 50, 64000, 32000, 16000, 5),
            "throughput counts total payload once");
        var wrong = new MemorySweep(1, 3);
        wrong.Accept("sweep 10000000 1 32 256 6144 2 5");
        wrong.Accept("point 4 524288 262144 268435456 40000 80000 160000 5");
        Check(!wrong.Samples.Any(), "sweep thread mismatch");
        const string header = "sweep 10000000 1 32 256 6144 1 5 12";
        var adaptive = new MemorySweep(1);
        adaptive.Accept(header);
        for (int i = 0; i < 9; i++)
            adaptive.Accept($"point {4 << i} 1048576 131072 67108864 100000 200000 400000 0 134217728 268435456 120");
        adaptive.Accept("done");
        var point = adaptive.Samples.First();
        Check(adaptive.Complete && point is { Ns: 12.5, Read: 6400, Write: 6400, Copy: 6400 }
            && point.Diagnostics is { ShortestMs: 10, BackgroundPermille: 120 }, "adaptive work normalized by operation");
        Check(point.Quality(true) == "Высокая" && point.Quality(false) == "Средняя"
            && (point with { Noise = 1 }).Quality(true) == "Средняя" && (point with { Noise = 3 }).Quality(true) == "Низкая"
            && (point with { Diagnostics = new(200, 10) }).Quality(true) == "Низкая"
            && (point with { Diagnostics = new(null, 10) }).Quality(true) == "Средняя"
            && (point with { Diagnostics = new(0, 5) }).Quality(true) == "Средняя", "quality thresholds and missing CPU");
        foreach (var tail in new[] { "134217728 268435456 1002", "1 268435456 100", "134217728 0 0", "0" })
        {
            var bad = new MemorySweep(1);
            bad.Accept(header);
            bad.Accept($"point 4 1048576 131072 67108864 100000 200000 400000 0 {tail}");
            Check(!bad.Samples.Any(), "reject malformed adaptive point");
        }
        var csv = Path.GetTempFileName();
        try
        {
            SweepReport.Export(multi.Snapshot(), csv);
            var lines = File.ReadAllLines(csv);
            Check(lines.Length == 10 && lines.All(x => x.Split(';').Length == 25)
                && lines[1].Contains(";CPU-Z TXT;11;12;13;28;4;") && lines[1].EndsWith(";да;нет;да;нет;;;;"),
                "CSV timings and scatter flags");
            SweepReport.Export(adaptive.Snapshot(), csv);
            Check(File.ReadAllLines(csv)[1].EndsWith(";12;Высокая"), "adaptive CSV background and quality");
        }
        finally { File.Delete(csv); }
        Check(new[] { 1, 8, 64, 256 }.Select(SweepResult.Count).SequenceEqual(new[] { 9, 12, 15, 17 }),
            "sweep supported buffer sizes");
        var sweep = new MemorySweep(1);
        sweep.Accept("sweep 10000000 1 32 256 6144");
        for (int i = 0; i < 9; i++)
            sweep.Accept($"point {4 << i} 262144 131072 33554432 10000 20000 40000 {i}");
        Check(!sweep.Complete && sweep.Samples[0] == new SweepPoint(4, 50, 32000, 16000, 8000),
            "sweep nanoseconds and payload MiB/s");
        sweep.Accept("done");
        var old = sweep.Snapshot();
        var json = System.Text.Json.JsonSerializer.Serialize(new { old.Started, old.Limit, old.Pinned, old.L1, old.L2, old.L3, old.Points });
        Check(System.Text.Json.JsonSerializer.Deserialize<SweepResult>(json) is { Valid: true, Threads: 1, Repeats: 3 },
            "alpha.6 history defaults");
        Check(sweep.Complete && sweep.Snapshot().L3 == 6144 && sweep.Samples[8].Noise == 8, "sweep full protocol");
        foreach (var limit in new[] { 8, 64, 256 })
        {
            var large = new MemorySweep(limit);
            large.Accept("sweep 10000000 0 0 0 0");
            for (int kib = 4; kib <= limit * 1024; kib *= 2)
                large.Accept($"point {kib} {Math.Max(262144, kib * 16)} 131072 {Math.Max(33554432, kib * 1024)} 10000 20000 40000 0");
            large.Accept("done");
            Check(large.Complete && large.Samples.Last().KiB == limit * 1024, $"sweep protocol up to {limit} MiB");
        }
        sweep.Accept("done");
        Check(!sweep.Complete, "sweep extra marker rejected");
        foreach (var bad in new[] { "sweep 0 0 0 0 0", "point 8 262144 131072 33554432 10000 20000 40000 0",
            "point 4 262144 131072 33554432 10000 20000 0 0", "point 4 262144 131072 33554432 10000 20000 40000 16", "done" })
        {
            var broken = new MemorySweep(1);
            broken.Accept("sweep 10000000 0 0 0 0");
            broken.Accept(bad);
            broken.Accept("done");
            Check(!broken.Complete && broken.Samples.Count == 0, "sweep incomplete protocol rejected");
        }
    }

    static void CheckSweepWindow()
    {
        var folder = Path.Combine("research", "memcore", "sweep-" + Guid.NewGuid().ToString("N"));
        var dialog = new SweepWindow(folder);
        dialog.Show();
        dialog.UpdateLayout();
        void Run(bool cancel)
        {
            dialog.Start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (cancel) dialog.Start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var watch = Stopwatch.StartNew();
            while (!dialog.Limit.IsEnabled && watch.Elapsed.TotalSeconds < 25)
            {
                dialog.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                Thread.Sleep(10);
            }
            Check(dialog.Limit.IsEnabled, "sweep " + dialog.Status.Text);
        }
        Check(dialog.Limit.SelectedIndex == 2 && !Directory.Exists(folder), "sweep idle defaults");
        Directory.CreateDirectory("research/memcore");
        Save(dialog, "research/memcore/sweep-idle.png");
        dialog.Threads.SelectedIndex = Math.Min(3, dialog.Threads.Items.Count - 1);
        Check(dialog.Adaptive.IsChecked == false, "fixed sweep by default");
        dialog.Adaptive.IsChecked = true;
        Run(true);
        Check(!dialog.Export.IsEnabled, "no export after stop");
        Check(dialog.History.Items.Count == 0 && !Directory.Exists(folder), "sweep stop without saving");
        Run(false);
        dialog.UpdateLayout();
        Check(dialog.Rows.Children.Count == 15 && dialog.Progress.Value == 100 && dialog.History.Items.Count == 1,
            "sweep 64 MiB all points");
        var result = SweepResult.Recent(folder).Single();
        Check(dialog.Export.IsEnabled && result.Repeats == 5 && result.Threads == dialog.Threads.SelectedIndex + 1
            && result.Points.All(p => p.Diagnostics is { Valid: true, Adaptive: true }),
            "sweep metadata and export");
        Console.WriteLine(folder);
        foreach (var p in result.Points)
            Console.WriteLine($"{p.KiB} KiB   {p.Ns:F2} ns   {p.Read:F0}   {p.Write:F0}   {p.Copy:F0}");
        Save(dialog, "research/memcore/sweep.png");
        dialog.Adaptive.IsChecked = false;
        dialog.Limit.SelectedIndex = 0;
        Run(false);
        Check(SweepResult.Recent(folder).First().Points.All(p => p.Diagnostics is { Adaptive: false }),
            "fixed workload with CPU diagnostics");
        File.WriteAllText(Path.Combine(folder, "broken.json"), "{");
        var saved = new SweepWindow(folder) { Width = 650, Height = 510 };
        saved.Show();
        saved.History.SelectedIndex = 1;
        saved.Width = 650;
        saved.Height = 510;
        saved.UpdateLayout();
        Save(saved, "research/memcore/sweep-small.png");
        Check(saved.Rows.Children.Count == 15 && saved.History.Items.Count == 2 &&
            saved.DelayGraph.Children.Count > 15 && saved.SpeedGraph.Children.Count > 45,
            "sweep compact graph and history recovery");
        saved.Close();
        dialog.Close();
    }
}
