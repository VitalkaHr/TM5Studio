using System.Diagnostics;
using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Studio;

public partial class MainWindow
{
    static readonly Brush Pending = new SolidColorBrush(Color.FromRgb(39, 52, 72));
    static readonly Brush Current = new SolidColorBrush(Color.FromRgb(120, 181, 255));
    static readonly Brush Done = new SolidColorBrush(Color.FromRgb(83, 228, 186));
    readonly Stopwatch temperatureAge = new();
    int[] sequence = [];
    int? reportedTotal;
    WindowSignals? windows;
    SessionAlerts alerts = new();
    bool minimizePending;

    async void EnablePackage(object sender, RoutedEventArgs e)
    {
        await monitor.ToggleAsync();
        if (!closed && monitor.Status == HelperAccount.Message)
            MessageBox.Show(this, monitor.Status, "TM5 Studio");
    }

    void UpdateTemperature()
    {
        if (temperatureAge.Elapsed.TotalSeconds > 5) package = null;
        SessionCpu.Content = package is double cpu ? $"{cpu:F0} °C" :
            monitor.Polling ? "Остановить" : "Включить";
    }

    void RestoreOriginal(object sender, RoutedEventArgs e)
    {
        minimizePending = false;
        windows?.Show();
    }

    void LoadSequence()
    {
        sequence = Cycle.Sequence(File.ReadLines(Path.Combine(vm.Location, "bin", Engine.Profiles[Profile.SelectedIndex] + ".cfg")));
        DrawSequence(null);
    }

    void DrawSequence(TestProgress? progress, bool completed = false)
    {
        if (progress?.Total is > 0 and <= 32) reportedTotal = progress.Total;
        int count = reportedTotal ?? sequence.Length;
        bool mapped = count == sequence.Length;
        var done = completed && count > 0 ? count : Cycle.Finished(progress);
        var percent = count > 0 && done is int n ? 100 * n / count : 0;
        CycleBar.Value = percent;
        CycleSummary.Text = count == 0 ? "—" : done == null ? $"Шагов в профиле: {count}" :
            $"Завершено {done} из {count}  ·  {percent}%";
        if (SequencePanel.Children.Count != count)
        {
            SequencePanel.Children.Clear();
            for (int i = 0; i < count; i++)
                SequencePanel.Children.Add(new Border
                {
                    CornerRadius = new(4),
                    Margin = new(1, 1, 2, 1),
                    Child = new TextBlock
                    {
                        FontSize = 12,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        FontWeight = FontWeights.SemiBold
                    }
                });
        }
        for (int i = 0; i < count; i++)
        {
            var box = (Border)SequencePanel.Children[i];
            var label = (TextBlock)box.Child;
            bool current = !completed && progress?.Step == i + 1;
            box.Background = current ? Current : i < done ? Done : Pending;
            label.Foreground = current || i < done ? Brushes.Black : Brushes.LightSteelBlue;
            label.Text = mapped ? sequence[i].ToString() : "·";
            box.ToolTip = $"Шаг {i + 1}" + (mapped ? $" · Тест №{sequence[i]}" : "") +
                (current ? " · Выполняется" : i < done ? " · Завершён" : "");
        }
    }

    void Notify(Result result)
    {
        var cue = alerts.Observe(result, stopping);
        if (cue == Cue.None) return;
        minimizePending = false;
        windows?.Show();
        if (Sounds.IsChecked != true) return;
        try
        {
            (cue == Cue.Error ? SystemSounds.Hand : SystemSounds.Asterisk).Play();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        { /* Audio availability must not affect a session. */ }
    }
}
