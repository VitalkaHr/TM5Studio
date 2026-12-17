using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Studio;

internal sealed record DetectionReport(string Simd, int[] Hits)
{
    internal static int Trials(int index) => 3 * Enumerable.Range(1, MemCoreProgress.Plan[index].Phases.Length - 1)
        .Count(p => index == 8 || MemCoreProgress.Reads(index, p));
    internal static int Total => Enumerable.Range(0, MemCoreProgress.Plan.Length).Sum(Trials);
    internal static DetectionReport? Parse(string[] lines, int exit)
    {
        int count = MemCoreProgress.Plan.Length;
        if (lines.Length != count + 2 || lines[0] is not ("clean SSE2" or "clean AVX2")) return null;
        var hits = new int[count];
        for (int i = 0; i < count; ++i)
        {
            if (lines[i + 1].Split(' ') is not ["detected", var k, var h, var n] ||
                k != i.ToString() || n != Trials(i).ToString() ||
                !int.TryParse(h, out hits[i]) || hits[i] < 0 || hits[i] > Trials(i)) return null;
        }
        bool full = hits.Sum() == Total;
        if (exit != (full ? 0 : 1) || lines[^1] != (full ? "complete" : "missed")) return null;
        return new(lines[0][6..], hits);
    }
}

public partial class DetectionWindow : Window
{
    readonly List<TextBlock> labels = [];
    Process? engine;

    internal DetectionWindow()
    {
        InitializeComponent();
        WindowFit.Attach(this, 410, 530);
        for (int i = 0; i < MemCoreProgress.Plan.Length; ++i)
        {
            var row = new DockPanel { Height = 27, Background = i % 2 == 0
                ? new SolidColorBrush(Color.FromRgb(22, 31, 45)) : Brushes.Transparent };
            var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
            DockPanel.SetDock(label, Dock.Right);
            row.Children.Add(label);
            labels.Add(label);
            row.Children.Add(new TextBlock { Text = MemCoreProgress.Plan[i].Name, Margin = label.Margin,
                VerticalAlignment = VerticalAlignment.Center });
            Rows.Children.Add(row);
        }
        ResetRows();
        Closed += (_, _) => Cancel();
    }

    void ResetRows()
    {
        for (int i = 0; i < labels.Count; ++i)
        {
            labels[i].Text = $"— / {DetectionReport.Trials(i)}";
            labels[i].Foreground = Brushes.LightSteelBlue;
        }
    }

    void Cancel()
    {
        try { if (engine is { HasExited: false }) engine.Kill(); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        { CrashLog.Write("MemCore diagnostic stop", ex); }
    }

    async void Run(object sender, RoutedEventArgs e)
    {
        if (engine != null) return;
        Start.IsEnabled = false;
        ResetRows();
        Summary.Text = "Проверка…";
        Summary.Foreground = Brushes.LightSteelBlue;
        Detail.Text = "Выполняется контрольный проход и проверка искажений.";
        try
        {
            var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "MemCore.exe"), "--diagnose-all")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            engine = Process.Start(info) ?? throw new IOException("Не удалось запустить MemCore.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var lines = new List<string>();
            while (await engine.StandardOutput.ReadLineAsync(timeout.Token) is string line)
            {
                if (lines.Count >= labels.Count + 2) throw new InvalidDataException();
                lines.Add(line);
            }
            await engine.WaitForExitAsync(timeout.Token);
            var report = DetectionReport.Parse(lines.ToArray(), engine.ExitCode);
            if (report == null)
            {
                Summary.Text = "Нет подтверждённого результата";
                Summary.Foreground = Brushes.Orange;
                Detail.Text = lines.FirstOrDefault() == "busy" ? "Закройте другой тест TM5 или MemCore."
                    : "Проверьте комплектность сборки и повторите самодиагностику.";
                return;
            }
            int hits = report.Hits.Sum();
            Summary.Text = $"Обнаружено {hits} из {DetectionReport.Total} · {(double)hits / DetectionReport.Total:P1}";
            Summary.Foreground = hits == DetectionReport.Total ? Brushes.Aquamarine : Brushes.LightSalmon;
            Detail.Text = $"{report.Simd} · 3 потока · контрольный проход без ошибок";
            for (int i = 0; i < labels.Count; ++i)
            {
                int total = DetectionReport.Trials(i);
                labels[i].Text = $"{report.Hits[i]} / {total}";
                labels[i].Foreground = report.Hits[i] == total ? Brushes.Aquamarine : Brushes.LightSalmon;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or OperationCanceledException
            or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Cancel();
            Summary.Text = "Самодиагностика прервана";
            Summary.Foreground = Brushes.Orange;
            Detail.Text = ex is OperationCanceledException ? "Истекло время ожидания." : ex.Message;
        }
        finally
        {
            engine?.Dispose();
            engine = null;
            Start.Content = "Повторить";
            Start.IsEnabled = true;
        }
    }
}
