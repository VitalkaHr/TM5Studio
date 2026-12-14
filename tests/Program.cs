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
        var window = new MainWindow();
        window.Show();
        window.UpdateLayout();
        var panel = (FrameworkElement)window.Content;
        Check(((Button)window.FindName("Action")).IsEnabled == (source != null) && ((Dashboard)window.DataContext).Free != "—", "dashboard ready");
        var bmp = new RenderTargetBitmap((int)panel.ActualWidth, (int)panel.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(panel);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var file = File.Create("preview.png");
        encoder.Save(file);
        window.Close();
    }
}
