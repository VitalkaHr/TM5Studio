using Studio;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Diagnostics;
class Tests
{
    static void Check(bool value, string label)
    {
        if (!value) throw new Exception(label);
        Console.WriteLine("OK " + label);
    }
    [STAThread]
    static void Main(string[] args)
    {
        var app = new Application();
        if (args.Contains("--portable-check"))
        {
            Check(Engine.Portable && Engine.Data == Path.Combine(AppContext.BaseDirectory, "Data"), "portable data");
            var path = Engine.Locate()!;
            Check(Engine.SavePath(path) == "TM5" && Engine.RestorePath("TM5") == path, "relative TM5 folder");
            Engine.Check(path, 0);
            Check(Engine.RestorePath("missing") == path, "moved fallback");
            return;
        }
        if (args.Contains("--stub"))
        {
            app.Run(new Window { Title = "TM5 Studio test stub", Width = 180, Height = 80, ShowActivated = false });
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
        using var stub = Process.Start(Environment.ProcessPath!, "--stub")!;
        using var stop = new ManualResetEvent(false);
        try
        {
            var watch = Task.Run(() => Engine.Watch(stub, stop));
            Thread.Sleep(1500);
            Check(!stub.HasExited, "stub alive");
            stop.Set();
            Check(watch.Wait(8000) && stub.ExitCode == 0, "graceful exit");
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
        string? cpu = null;
        sensors.Package += text => cpu = text;
        sensors.Show();
        sensors.UpdateRows([new Reading("cpu", "Test", "CPU Package", "°C", 42)]);
        Check(cpu != null && cpu.Contains("42"), "CPU package shown");
        sensors.UpdateRows([]);
        Check(cpu == "", "missing sensor cleared");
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
        window.Close();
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
