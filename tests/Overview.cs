using Studio;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

partial class Tests
{
    static void CheckProfiles()
    {
        Check(Hardware.FirmwareDate("20240229000000.000000+000") == "29.02.2024" &&
            Hardware.FirmwareDate("20230229") == "—" && Hardware.FirmwareDate(null) == "—", "BIOS date and unknown date");
        var empty = Hardware.Empty("Offline");
        Check(empty.SlotSummary == "Нет данных" && empty.MemoryType == "Нет данных", "no WMI fields");
        var ram = new MemoryModule("A2", "16 ГБ", "DDR4", "3200 МТ/с", "Demo", "Test");
        var computer = empty with { Modules = [ram, ram with { Slot = "B2" }], TotalSlots = 4 };
        Check(computer.MemoryType == "DDR4" && computer.MemorySpeed == "3200 МТ/с" &&
            computer.SlotSummary.Contains("Свободно 2") &&
            (computer with { TotalSlots = 1 }).SlotSummary.Contains("—"), "slot consistency and RAM summary");

        string root = Path.Combine(Path.GetTempPath(), "TM5Studio-PC-" + Guid.NewGuid().ToString("N"));
        try
        {
            var a = new ComputerProfile(root, "first-machine");
            var b = new ComputerProfile(root, "second-machine");
            Check(a.Read() != b.Read() && !Directory.Exists(root), "opening overview does not create alias files");
            a.Save("Рабочий ПК");
            Check(new ComputerProfile(root, "FIRST-MACHINE").Read() == "Рабочий ПК" && b.Read() == b.DefaultName,
                "separate computer names on one drive");
            Check(!ComputerProfile.Valid("  ") && !ComputerProfile.Valid("A\nB") &&
                !ComputerProfile.Valid(new string('x', 49)), "invalid names");
            var capture = new RunCapture(Guid.NewGuid(), DateTimeOffset.UtcNow, "Demo") { ComputerName = a.Read() };
            capture.Observe(0, null, 55);
            var run = capture.Finish(1, Result.Stopped);
            RunHistory.Save(Path.Combine(root, run.Id.ToString("N")), run);
            a.Save("Новое имя");
            var old = RunHistory.Load(root).Single();
            Check(old.ComputerName == "Рабочий ПК" && !DiagnosticReport.Build(old, "Stopped").Contains("Рабочий ПК"),
                "name at run start retained, omitted from export");
            File.WriteAllText(Directory.GetFiles(Path.Combine(root, "Computers")).Single(), "bad\nname");
            Check(a.Read() == a.DefaultName, "corrupt alias fallback");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    static void CheckRename()
    {
        var root = Path.Combine(Path.GetTempPath(), "TM5Studio-Rename-" + Guid.NewGuid().ToString("N"));
        var profile = new ComputerProfile(root, "test");
        var window = new MainWindow(profile);
        try
        {
            window.Show();
            window.UpdateLayout();
            var dashboard = (Dashboard)window.DataContext;
            dashboard.Idle = false;
            dashboard.Clock.Restart();
            dashboard.Refresh();
            window.TestNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.HomeNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(window.HomeStop.IsVisible && dashboard.Clock.IsRunning && !window.Body.IsVisible,
                "active session remains accessible on overview");
            dashboard.Clock.Stop();
            dashboard.Idle = true;
            dashboard.Refresh();
            window.HomeNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!window.HomeStop.IsVisible, "stop hidden when idle");
            window.Rename.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.NameEditor.Text = "Ноутбук";
            window.Rename.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(profile.Read() == "Ноутбук" && window.ComputerTitle.Text == "Ноутбук" &&
                !window.NameEditor.IsVisible, "rename via dashboard");
        }
        finally
        {
            window.Close();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    static void PreviewOverview()
    {
        var window = new MainWindow();
        window.Show();
        var frame = new DispatcherFrame();
        int seconds = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            seconds++;
            if (seconds < 6 || (seconds < 30 && ((Hardware)window.Passport.DataContext).Processor.Contains("Чтение"))) return;
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
        var hardware = (Hardware)window.Passport.DataContext;
        Check(!hardware.Processor.Contains("Чтение") && hardware.Windows != "Нет данных" &&
            hardware.Installed != "Нет данных", "live WMI passport");
        Directory.CreateDirectory("research/v0.3.0");
        Save(window, "research/v0.3.0/local.png");
        // Render a separate example with no identifiers, paths or real telemetry.
        window.Passport.DataContext = new Hardware("AMD Ryzen 7 7700", "Ядер: 8     Потоков: 16",
            "ASUS PRIME B650-PLUS", "3014", "2 из 4",
            [new("DIMM A2", "16 ГБ", "DDR5", "5600 МТ/с", "Demo", "Demo"),
             new("DIMM B2", "16 ГБ", "DDR5", "5600 МТ/с", "Demo", "Demo")])
            { Model = "Демонстрационная сборка", Windows = "Windows 11 Pro 64-bit · 26100", BiosDate = "12.09.2025",
              Installed = "32 ГБ", TotalSlots = 4 };
        window.ComputerTitle.Text = "Рабочая станция";
        window.Footer.Visibility = Visibility.Collapsed;
        window.CpuValue.Text = "28 %";
        window.CpuDetail.Text = "AMD Ryzen 7 7700";
        window.RamValue.Text = "12,8 из 32 ГБ";
        window.RamDetail.Text = "40 %   ·   Свободно 19,2 ГБ";
        window.TempValue.Text = "48 °C";
        window.TempDetail.Text = "Core (Tctl/Tdie)";
        window.PagesValue.Text = "3";
        window.Profile.SelectedIndex = 0;
        window.Status.Text = "Готов к запуску";
        window.OverviewPlan.Text = "5 мин · VirtualAlloc";
        window.VersionTag.Text = "v0.3.0  Portable";
        window.TempPeak.Text = "Макс. —";
        var random = new Random(11);
        for (int i = 0; i <= 60; i++)
        {
            window.CpuPeak.Text = "Пик " + window.CpuGraph.Update(i+200, i == 60 ? 28 : 10 + random.Next(38)) + " %";
            window.RamPeak.Text = "Пик " + window.RamGraph.Update(i+200, i == 60 ? 40 : 35 + (i / 12)) + " %";
            window.TempGraph.Update(i+200, i == 60 ? 48 : 46 + random.Next(6));
            window.PagesPeak.Text = "Пик " + window.PagesGraph.Update(i+200, i == 60 ? 3 : random.Next(9));
        }
        window.UpdateLayout();
        Save(window, "research/v0.3.0/overview-demo.png");
        window.Close();
    }
}
