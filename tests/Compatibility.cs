using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Studio;

partial class Tests
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern nint CreateWindowEx(int ex, string cls, string text, uint style, int x, int y, int w, int h,
        nint parent, nint id, nint instance, nint param);

    static void StubWindow(Application app)
    {
        var window = new Window { Title = "TM5 Studio test stub", Width = 180, Height = 80, ShowActivated = false };
        window.SourceInitialized += (_, _) =>
        {
            var parent = new WindowInteropHelper(window).Handle;
            foreach (var (id, value) in new[] { (450, "Demo"), (400, "2"), (453, "12 / 32"), (402, "3"), (452, "0:01:01") })
                if (CreateWindowEx(0, "Static", value, 0x40000000, 0, 0, 1, 1, parent, id, 0, 0) == 0)
                    throw new Exception("CreateWindowEx");
        };
        bool first = true;
        window.Closing += (_, e) => { e.Cancel = first; first = false; };
        app.Run(window);
    }

    static void FakeSensors(Guid id)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", Sensors.Pipe(id), PipeDirection.Out);
            pipe.Connect(5000);
            using var writer = new StreamWriter(pipe) { AutoFlush = true };
            for (int i = 0; i < 100; i++)
            {
                writer.WriteLine(JsonSerializer.Serialize(new[] { new Reading("/amdcpu/0/temperature/0", "Test", "Core (Tctl/Tdie)", "°C", 50 + i) }));
                Thread.Sleep(100);
            }
        }
        catch (IOException) { }
    }

    static void CheckBackground()
    {
        var monitor = new SensorMonitor(info =>
        {
            info.UseShellExecute = false;
            info.Verb = "";
            info.CreateNoWindow = true;
            return Process.Start(info)!;
        });
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        timer.Tick += (_, _) => { monitor.Stop(); frame.Continue = false; };
        var viewer = new SensorWindow(monitor);
        viewer.Show();
        int received = 0;
        monitor.Changed += () =>
        {
            if (Sensors.CpuTemperature(monitor.Latest) == null) return;
            if (++received == 1) viewer.Close();
            if (received == 2 && !viewer.IsVisible) monitor.Stop();
        };
        timer.Start();
        var polling = monitor.ToggleAsync();
        polling.ContinueWith(_ => Application.Current.Dispatcher.BeginInvoke(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
        timer.Stop();
        Check(polling.IsCompletedSuccessfully && received >= 2 && !monitor.Polling && monitor.Latest.Length == 0,
            "sensor pipe survives viewer close and clears on stop");
    }

    static void CheckCompatibility()
    {
        var wrong = "S-1-0-0";
        var id = Guid.NewGuid().ToString("N");
        Check(Engine.Host(["--host", id, "0", "1", "10", "", wrong]) == HelperAccount.Mismatch &&
            Sensors.Run(["--sensors", id, wrong]) == HelperAccount.Mismatch, "reject different account before IPC");
        var amd = new Reading("/amdcpu/0/temperature/0", "AMD", "Core (Tctl/Tdie)", "°C", 55);
        var intel = new Reading("/intelcpu/0/temperature/0", "Intel", "CPU Package", "°C", 60);
        Check(Sensors.CpuTemperature([amd, intel]) == intel &&
              Sensors.CpuTemperature([intel with { Id = "/gpu/0" }, amd]) == amd, "CPU priority and GPU exclusion");
        Check(Sensors.CpuTemperature([intel with { IsCpu = false }, amd with { IsCpu = true, Id = "/other" }])?.Value == 55,
            "hardware type overrides sensor identifier");
        foreach (var name in new[] { "Core (Tctl/Tdie)", "CPU (Tctl/Tdie)", "CPU Die (average)" })
            Check(Sensors.CpuTemperature([amd with { Name = name }])?.Value == 55, name);
        var path = Path.GetTempFileName();
        try
        {
            var tail = new JournalTail();
            var bytes = Encoding.UTF8.GetBytes("\uFEFFОшибка в тесте 7\r\n");
            File.WriteAllBytes(path, bytes[..4]);
            tail.Update(path, false);
            using (var stream = File.Open(path, FileMode.Append)) stream.Write(bytes.AsSpan(4));
            Check(tail.Update(path, false) && tail.Display == "Ошибка в тесте 7\r\n" &&
                !tail.Update(path, false), "fragmented UTF-8 BOM log, no duplicate reads");
            File.AppendAllText(path, string.Concat(Enumerable.Repeat("123456789\n", 16000)) +
                "0:00:01  Testing completed in 1, no errors.");
            tail.Update(path, true);
            Check(tail.Display.Length <= 16384 && tail.Outcome(true, false, false) == Result.Errors,
                "early errors survive display limit and final drain");
            File.WriteAllText(path, "0:00:01  Testing completed in 1, no errors.");
            tail.Update(path, false);
            Check(tail.Outcome(false, false, false) == Result.Waiting, "partial line cannot confirm success");
            tail.Update(path, true);
            Check(tail.Outcome(true, false, false) == Result.Passed && tail.Outcome(true, true, false) == Result.Stopped &&
                tail.Outcome(true, true, true) == Result.Fault, "truncation, final line and result priority");
        }
        finally { File.Delete(path); }
    }
}
