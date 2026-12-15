using System.Windows;

namespace Studio;

public partial class MainWindow
{
    TestOptions options = new();

    void Configure(object sender, RoutedEventArgs e)
    {
        if (!vm.Idle) return;
        var dialog = new PreparationWindow(options, Mode.SelectedIndex == 0) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        options = dialog.Options;
        RefreshPlan();
    }

    void RefreshPlan()
    {
        var plan = LaunchPlan.Calculate(MemoryState.Read(), options, Environment.ProcessorCount, Mode.SelectedIndex == 0);
        string memory = options.Native ? "TM5" : plan.Error == null ? $"≈{plan.Target} МиБ" : "проверить";
        string limit = options.Limit > 0 ? $" · {options.Limit} °C" : "";
        PlanButton.Content = $"Память и защита · {memory}{limit}";
        PlanButton.ToolTip = plan.Error ?? plan.Warning ?? plan.Description;
        PlanButton.Foreground = plan.Error == null && plan.Warning == null ? System.Windows.Media.Brushes.Aquamarine :
            System.Windows.Media.Brushes.SandyBrown;
    }

    GuardStop Guard() => RunSetup.Check(options.Limit, package, temperatureAge.Elapsed.TotalSeconds);

    void CheckGuard()
    {
        if (!vm.Clock.IsRunning || stopping || capture?.Setup is not { Limit: > 0 } setup) return;
        var reason = Guard();
        if (reason == GuardStop.None) return;
        capture.Setup = setup with { Reason = reason };
        RequestStop();
        ShowState(capture.Setup.ReasonText, true);
    }

    LaunchPlan? ConfirmPlan()
    {
        var state = MemoryState.Read();
        var plan = LaunchPlan.Calculate(state, options, Environment.ProcessorCount, Mode.SelectedIndex == 0);
        string? error = plan.Error ?? (Guard() switch
        {
            GuardStop.Overheat => "Температура CPU уже достигла заданного порога.",
            GuardStop.SensorLost => "Включите опрос в панели сеанса и дождитесь температуры CPU либо отключите порог.",
            _ => null
        });
        if (error != null)
        {
            MessageBox.Show(this, error, "Проверка перед запуском", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        var text = $"{Profile.SelectedItem} · {Duration.SelectedItem} минимум\n{Mode.SelectedItem}\n{plan.Description}\n" +
            $"Свободно ОЗУ {state!.Available} МиБ · запас выделения {state.CommitFree} МиБ\n" +
            (options.Limit > 0 ? $"Остановка при {options.Limit} °C или потере датчика.\n" : "") +
            (plan.Warning == null ? "" : "\n" + plan.Warning + "\n") +
            "\nФактический объём определяет TM5. Сохраните работу. Запустить тест?";
        if (MessageBox.Show(this, text, "TM5 Studio", MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No) != MessageBoxResult.Yes) return null;
        if (Guard() == GuardStop.None) return plan;
        MessageBox.Show(this, "После подтверждения температура CPU недоступна или достигнут порог. Запуск отменён.");
        return null;
    }
}
