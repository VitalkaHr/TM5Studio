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
