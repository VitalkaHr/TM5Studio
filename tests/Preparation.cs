using Studio;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Controls;

partial class Tests
{
    [StructLayout(LayoutKind.Sequential)]
    struct ScreenRect { public int Left, Top, Right, Bottom; }
    delegate bool DisplayCallback(nint handle, nint dc, ref ScreenRect rect, nint data);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(nint dc, nint clip, DisplayCallback callback, nint data);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint handle, out ScreenRect rect);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint handle, nint after, int x, int y, int w, int h, uint flags);

    static void CheckMonitors(Window window)
    {
        var screens = new List<ScreenRect>();
        EnumDisplayMonitors(0, 0, (nint monitor, nint dc, ref ScreenRect rect, nint data) =>
        {
            screens.Add(rect);
            return true;
        }, 0);
        if (screens.Count < 2) return;
        var handle = new WindowInteropHelper(window).Handle;
        foreach (var screen in screens.OrderBy(s => s.Left).Reverse())
        {
            int width = Math.Min(860, screen.Right - screen.Left - 80);
            int height = Math.Min(610, screen.Bottom - screen.Top - 100);
            if (width < 400 || height < 300) continue;
            SetWindowPos(handle, 0, screen.Left + 20, screen.Top + 20, width, height, 0x14);
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            SetWindowPos(handle, 0, screen.Left + 20, screen.Bottom - height + 40, width, height, 0x14);
            // End of an interactive move. Windows normally sends this after dragging.
            SendMessage(handle, 0x0232, 0, 0);
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Check(GetWindowRect(handle, out var r) && r.Left >= screen.Left && r.Right <= screen.Right &&
                r.Top >= screen.Top && r.Bottom <= screen.Bottom, $"monitor bounds at {screen.Left},{screen.Top}");
        }
    }
    [DllImport("user32.dll")] static extern nint SendMessage(nint hwnd, int message, nint w, nint l);

    static void CheckPlans()
    {
        var ram = new MemoryState(16384, 8192, 12288);
        var plan = LaunchPlan.Calculate(ram, new(), 8, true);
        Check(plan.Error == null && plan.Target + plan.Reserve == ram.Available && plan.Reserve >= ram.Total / 10 &&
            plan.Target % 16 == 0, "automatic memory budget");
        var manual = LaunchPlan.Calculate(ram, new(2048, 2, 80), 8, true);
        Check(manual.Arguments == "Cores=2 Reserved Memory for Windows (Mb)=6144" && manual.Error == null, "manual TM5 command");
        Check(LaunchPlan.Calculate(ram, new(Native: true), 8, true).Arguments == "Cores=0", "original TM5 mode");
        Check(LaunchPlan.Calculate(ram, new(2048, 1), 8, true).Error != null &&
            LaunchPlan.Calculate(ram, new(2048, 1), 8, false).Error == null, "VirtualAlloc window per thread");
        Check(LaunchPlan.Calculate(ram with { CommitFree = 600 }, new(), 8, true).Error?.Contains("59942") == true &&
            LaunchPlan.Calculate(ram with { Available = 512 }, new(), 8, true).Error != null, "memory and commit shortage");
        Check(LaunchPlan.Calculate(ram with { CommitFree = 2500 }, new(), 8, true) is { Target: <= 1988, Warning: not null },
            "commit cap and warning");
        Check(LaunchPlan.Calculate(ram, new(0, 9), 8, true).Error != null &&
              LaunchPlan.Calculate(ram, new(0, 0, 150), 8, true).Error != null, "invalid options");
        Check(RunSetup.Check(0, null, 50) == GuardStop.None && RunSetup.Check(80, 79.9, 1) == GuardStop.None &&
            RunSetup.Check(80, 80, 0) == GuardStop.Overheat && RunSetup.Check(80, null, 0) == GuardStop.SensorLost &&
            RunSetup.Check(80, 67, 6) == GuardStop.SensorLost, "threshold and stale sensor");
        Check(RunSetup.ActualMiB("0:00:08  Тестируется 592 MB x 4 (19%)") == 2368 &&
            RunSetup.ActualMiB("Testing 1152 MB x 1") == 1152 &&
            RunSetup.ActualMiB("Testing 2147483647 MB x 2") == null, "actual allocation from RU and EN logs");
        var guarded = new RunCapture(Guid.NewGuid(), DateTimeOffset.UtcNow, "Demo")
        {
            Setup = new RunSetup(2048, 2, 80, 2016, GuardStop.Overheat)
        };
        guarded.Observe(0, 80, 60);
        var report = DiagnosticReport.Build(guarded.Finish(1, Result.Stopped), "Остановлено");
        Check(report.Contains("Порог CPU 80 °C достигнут") && report.Contains("2016 МиБ"), "report includes thermal stop and actual allocation");
        var folder = Path.Combine(Path.GetTempPath(), "TM5Studio-Setup-" + Guid.NewGuid().ToString("N"));
        var result = guarded.Finish(1, Result.Stopped);
        var runFolder = Path.Combine(folder, result.Id.ToString("N"));
        try
        {
            RunHistory.Save(runFolder, result);
            Check(RunHistory.Load(folder).Single().Setup == result.Setup, "history preserves protection settings");
            RunHistory.Save(runFolder, result with { Setup = new(0, -1, 200) });
            Check(RunHistory.Load(folder).Count == 0, "invalid saved protection rejected");
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        var pref = new Preferences("", 0, 0, 0, Options: new TestOptions(2048, 2, 80));
        Check(System.Text.Json.JsonSerializer.Deserialize<Preferences>(System.Text.Json.JsonSerializer.Serialize(pref)) == pref,
            "launch preferences round trip");
        Check(MemoryState.Read() is { Total: > 0, Available: > 0, CommitFree: > 0 }, "Windows memory query");
    }

    static void CheckLayout(MainWindow window, bool preview)
    {
        var original = new Size(window.Width, window.Height);
        Button Nav(string name) => (Button)window.FindName(name);
        void Click(string name) => Nav(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var home = (ScrollViewer)window.FindName("Overview");
        var profile = (ComboBox)window.FindName("Profile");
        var selection = profile.SelectedIndex;
        Check(home.IsVisible, "overview opens first");
        if (preview) CheckMonitors(window);
        if (preview) Directory.CreateDirectory("research/v0.3.0");
        foreach (var (w,h,dpi) in new[] { (1920,1080,100), (1366,768,100), (1280,720,100), (1366,768,125),
            (1280,720,150), (3840,2160,200), (800,600,100), (600,900,100) })
        {
            var work = new Size(w * 100d / dpi, h * 100d / dpi - 48);
            var fit = WindowFit.Initial(new Size(1020,780), work);
            Click("HomeNav");
            window.Width = fit.Width;
            window.Height = fit.Height;
            window.UpdateLayout();
            var scroll = (ScrollViewer)window.Content;
            if (preview) Save(window, $"research/v0.3.0/home-{w}x{h}-{dpi}.png");
            Check(home.IsVisible && Nav("GoTest").ActualWidth > 65 && Nav("TestNav").ActualHeight > 30 &&
                ((FrameworkElement)window.FindName("MemoryPanel")).ActualWidth > 205 &&
                scroll.ScrollableWidth <= 1, $"overview layout {w} {dpi}");
            Click("GoTest");
            window.UpdateLayout();
            Check(!home.IsVisible && profile.IsVisible && selection == profile.SelectedIndex, "navigation keeps selection");
            var button = (Button)window.FindName("Action");
            var plan = (Button)window.FindName("PlanButton");
            double bottom = plan.TranslatePoint(new Point(0, plan.ActualHeight), scroll).Y;
            double top = button.TranslatePoint(new Point(), scroll).Y;
            var name = $"{w}x{h}-{dpi}";
            if (preview) Save(window, $"research/v0.3.0/{name}.png");
            Console.WriteLine($"{name} client {scroll.ActualWidth}x{scroll.ActualHeight} scroll {scroll.ScrollableWidth}x{scroll.ScrollableHeight} gap {top-bottom}");
            Check(fit.Width < work.Width && fit.Height < work.Height && bottom <= top + 1 &&
                button.ActualHeight >= 30 && scroll.ScrollableWidth <= 1 && (w < 700 || scroll.ScrollableHeight <= 1), "adaptive layout " + name);
        }
        window.Width = original.Width;
        window.Height = original.Height;
        window.UpdateLayout();
        var dialog = new PreparationWindow(new(), true);
        dialog.Show();
        dialog.UpdateLayout();
        if (preview) Save(dialog, "research/v0.3.0/plan.png");
        ((TextBox)dialog.FindName("Threads")).Text = "9999";
        Check(!((Button)dialog.FindName("ApplyButton")).IsEnabled, "reject oversized thread count in UI");
        dialog.Close();
    }
}
