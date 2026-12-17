using Studio;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

partial class Tests
{
    static void CheckCoverage()
    {
        Check(AweBudget.Calculate(new(8192, 2178, 4096), 1024, 20, 4096) ==
            new AweBudget(1024, 130, 1024, 8192) &&
            AweBudget.Calculate(new(8192, 4096, 2177), 1024, 20, 4096).Limit == 1023 &&
            AweBudget.Calculate(new(8192, 4096, 8192), 1024, 1, 4096).Metadata == 6 &&
            AweBudget.Calculate(new(8192, 3072, 8192), 512, 20, 4096).Metadata == 65 &&
            AweBudget.Calculate(new(4096, 2048, 2048), 256, 20, 4096).Reserve == 512, "AWE metadata and reserve budget");
        var large = new CoverageSession(true, true, 20, map: true);
        for (int pass = 1; pass <= 20; ++pass)
        {
            string[] frame = ["coverage", pass.ToString(), "4096", "262144", (pass * 262144).ToString(),
                "34359738368", .. Enumerable.Repeat("2048", 128)];
            if (!large.Accept(frame, pass, new(pass, 1024, 1024))) throw new Exception("extended AWE map");
        }
        Check(large.Complete && large.Result is { HasMap: true } result &&
            result.Boundary(128) == 262144 && result.UniqueByPass[^1] == 5242880 &&
            !(result with { PagesPerPass = 262400, UniqueByPass = [262400] }).Valid, "AWE 20 GiB logical map and upper bound");
        var session = new CoverageSession(true, true, 3);
        BufferAllocation Buffer(int pass) => new(pass, 4, 512);
        string[] Row(int pass, int unique) =>
            ["coverage", pass.ToString(), "4096", "1024", unique.ToString(), "8589934592"];
        var mapped = new CoverageSession(true, true, 2, map: true);
        string[] Mapped(int pass, int unique, string n) => [.. Row(pass, unique), .. Enumerable.Repeat(n, 128)];
        Check(!mapped.Accept(Row(1, 1024), 1, Buffer(1)) &&
            mapped.Accept(Mapped(1, 1024, "8"), 1, Buffer(1)) &&
            !mapped.Accept(Mapped(2, 1025, "0"), 2, Buffer(2)) &&
            !mapped.Accept(Mapped(2, 1025, "-1"), 2, Buffer(2)) &&
            mapped.Accept(Mapped(2, 1152, "1"), 2, Buffer(2)) && mapped.Result?.HasMap == true,
            "map cells match growth, reject incomplete and invalid maps");
        var old = new PhysicalCoverage(4096, 8589934592, 1024, [1024]);
        Check(old.Valid && !old.HasMap && !(old with { NewPages = [new int[127]] }).HasMap,
            "legacy coverage has no invented locations");
        Check(BufferFault.Parse("mismatch 1 4 1048568 1 0 1 1", 1, 1)?.Cell == 127 &&
            BufferFault.Parse("mismatch 1 4 1048576 1 0 1 1", 1, 1) == null &&
            BufferFault.Parse("mismatch 1 4 4 1 0 1 1", 1, 1) == null &&
            BufferFault.Parse("mismatch 1 4 0 1 1 1 1", 1, 1) == null, "error map bounds");
        Check(!session.Complete && !session.Accept(Row(1, 1000), 1, Buffer(1))
            && !session.Accept(Row(2, 1024), 2, Buffer(2))
            && !session.Accept(Row(1, 1024), 1, null), "coverage requires first complete buffer");
        Check(session.Accept(Row(1, 1024), 1, Buffer(1))
            && !session.Accept(Row(1, 1024), 1, Buffer(1)) && !session.Accept(Row(2, 2049), 2, Buffer(2))
            && session.Accept(Row(2, 1043), 2, Buffer(2)) && !session.Accept(Row(3, 1042), 3, Buffer(3))
            && session.Accept(Row(3, 1094), 3, Buffer(3)) && session.Complete
            && session.Result?.UniqueByPass is [1024, 1043, 1094], "coverage growth and duplicate guards");
        var fixedFrames = new CoverageSession(true, false, 2);
        Check(fixedFrames.Accept(Row(1, 1024), 1, Buffer(1))
            && !fixedFrames.Accept(Row(2, 1025), 2, Buffer(1))
            && fixedFrames.Accept(Row(2, 1024), 2, Buffer(1)), "same mapping cannot grow");
        Check(!new CoverageSession(false, false, 1).Accept(Row(1, 1024), 1, Buffer(1)) &&
            !new PhysicalCoverage(4096, 1024, 1024, [1024]).Valid &&
            MemCoreWindow.Finish(3, "privilege", false).Title == "AWE недоступен", "no implicit coverage or privilege");
        var stop = new CoverageSession(true, true, 6, 2);
        var full = new CoverageSession(true, true, 5, 2);
        int[] totals = [1024, 1024, 1025, 1025, 1025];
        for (int i = 1; i <= totals.Length; ++i)
        {
            Check(!stop.ShouldStop && stop.Accept(Row(i, totals[i-1]), i, Buffer(i)) &&
                full.Accept(Row(i, totals[i-1]), i, Buffer(i)), $"coverage pass {i}");
        }
        Check(stop.ShouldStop && !stop.Complete && stop.Result!.Gain(2) == 1 &&
            stop.Result.ConsecutiveRepeats == 2 && !stop.Accept(Row(6, 1026), 6, Buffer(6)),
            "a single new page resets consecutive repeats");
        Check(full.Complete && !full.ShouldStop && !full.ConfirmStop(6, "plateau 5 2", 5),
            "last pass is a full completion");
        Check(stop.ConfirmStop(6, "plateau 5 2", 5) && !stop.ConfirmStop(0, "plateau 5 2", 5)
            && !stop.ConfirmStop(6, "plateau 4 2", 5) && !stop.ConfirmStop(6, "plateau 5 1", 5),
            "early exit requires matching count, threshold and code");
    }

    // Explicit invocation only. The normal suite never enables lock-pages privilege.
    static void CheckAweWindow()
    {
        var path = Path.Combine("research", "memcore", Guid.NewGuid().ToString("N"));
        var dialog = new MemCoreWindow(path);
        dialog.Show();
        Check(dialog.Awe.IsChecked == false && dialog.Awe.IsEnabled, "AWE off by default");
        dialog.Awe.IsChecked = true;
        dialog.Memory.SelectedItem = "Авто";
        Check(!dialog.Awe.IsEnabled && dialog.Awe.IsChecked == false, "no automatic AWE");
        dialog.Memory.SelectedItem = 512;
        Check(dialog.Awe.IsEnabled && dialog.Awe.IsChecked == false, "512 MiB explicit choice");
        dialog.Awe.IsChecked = true;
        dialog.Memory.SelectedItem = 1024;
        Check(dialog.Awe.IsEnabled && dialog.Awe.IsChecked == false, "1024 MiB explicit choice");
        dialog.Passes.SelectedItem = 20;
        dialog.Renew.IsChecked = dialog.Awe.IsChecked = true;
        Check(dialog.Capacity.Text.Contains("130") && dialog.Capacity.Text.Contains("AWE"), "live 1 GiB estimate without allocation");
        dialog.Memory.SelectedItem = 2048;
        Check(!dialog.Awe.IsEnabled && dialog.Awe.IsChecked == false, "larger allocation cannot enable AWE");
        dialog.Memory.SelectedItem = 4;
        dialog.Threads.SelectedItem = 2;
        dialog.Passes.SelectedItem = 3;
        dialog.Renew.IsChecked = dialog.Awe.IsChecked = true;
        Check(dialog.StopAfter.SelectedIndex == 0 && dialog.StopAfter.Items.Count == 2, "auto-stop opt-in");
        void Run(bool stop)
        {
            dialog.RunButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (stop) dialog.RunButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var watch = Stopwatch.StartNew();
            while (!dialog.Options.IsEnabled && watch.Elapsed.TotalSeconds < 15)
            {
                dialog.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                Thread.Sleep(5);
            }
            Check(dialog.Options.IsEnabled && dialog.Testing.Text == "0 МиБ", "AWE idle after run");
        }
        Run(true);
        var saved = new MemCoreHistory(path);
        Check(saved.Recent().Single() is { Coverage: null, Performance: null }, "no coverage on cancellation");
        Run(false);
        var entry = saved.Recent().First();
        Check(entry is { Performance.Physical: true, Coverage.Valid: true, Coverage.UniqueByPass.Length: 3 }
            && entry.Coverage.Summary == dialog.CoverageLabel.Text, "AWE UI and history " + dialog.Details.Text);
        Console.WriteLine(entry.Coverage!.Description);
        dialog.UpdateLayout();
        Save(dialog, "research/memcore/awe.png");
        Check(dialog.MapButton.IsEnabled && entry.Coverage.HasMap, "live page map persisted");
        var map = new MemoryMapWindow(entry);
        map.Show();
        map.UpdateLayout();
        Check(map.Pass.Items.Count == 3 && map.Tiles.Children.Count == 128, "map opens on last pass");
        Save(map, "research/memcore/map.png");
        map.Pass.SelectedIndex = 0;
        Check(map.Breakdown.Text.EndsWith("повторных 0"), "first pass fully new");
        map.Close();
        dialog.Renew.IsChecked = false;
        dialog.Passes.SelectedItem = 6;
        dialog.StopAfter.SelectedIndex = 2;
        Run(false);
        var early = saved.Recent().First();
        Check(early is { Percent: 50, Passes: 6, StopAfter: 2, AutoStopped: true, Performance: null,
            Coverage.UniqueByPass: [1024, 1024, 1024], Coverage.HasMap: true } && dialog.GrowthBars.Children.Count == 2 &&
            dialog.Stage.Text.Contains("Автоостановка") && !dialog.CompareButton.IsEnabled,
            "auto-stop after 3 of 6, retain coverage, exclude incomplete metrics");
        dialog.UpdateLayout();
        Save(dialog, "research/memcore/plateau.png");
        dialog.History.SelectedIndex = 2;
        Check(dialog.GrowthPanel.Visibility == Visibility.Collapsed, "no graph on cancellation");
        dialog.History.SelectedIndex = 0;
        Check(dialog.GrowthBars.Children.Count == 2, "history restores growth plot");
        dialog.Passes.SelectedItem = 2;
        Check(!dialog.StopAfter.IsEnabled && dialog.StopAfter.SelectedIndex == 0, "reset impossible threshold");
        dialog.Close();
    }
}
