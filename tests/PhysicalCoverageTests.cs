using Studio;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

partial class Tests
{
    static void CheckCoverage()
    {
        var session = new CoverageSession(true, true, 3);
        BufferAllocation Buffer(int pass) => new(pass, 4, 512);
        string[] Row(int pass, int unique) =>
            ["coverage", pass.ToString(), "4096", "1024", unique.ToString(), "8589934592"];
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
        dialog.Memory.SelectedItem = 4;
        dialog.Threads.SelectedItem = 2;
        dialog.Passes.SelectedItem = 3;
        dialog.Renew.IsChecked = dialog.Awe.IsChecked = true;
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
        dialog.Close();
    }
}
