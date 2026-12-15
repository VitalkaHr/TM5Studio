using System.Windows;
using System.Windows.Threading;

namespace Studio;

public partial class PreparationWindow : Window
{
    readonly bool virtualAlloc;
    public TestOptions Options { get; private set; }

    public PreparationWindow(TestOptions options, bool virtualAlloc)
    {
        InitializeComponent();
        WindowFit.Attach(this, 438, 462);
        this.virtualAlloc = virtualAlloc;
        Options = options;
        Native.IsChecked = options.Native;
        Target.Text = Format(options.Target);
        Threads.Text = Format(options.Threads);
        Limit.Text = Format(options.Limit);
        foreach (var field in new[] { Target, Threads, Limit }) field.TextChanged += (_, _) => Refresh();
        Native.Checked += (_, _) => Refresh();
        Native.Unchecked += (_, _) => Refresh();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => Refresh();
        Closed += (_, _) => timer.Stop();
        timer.Start();
        Refresh();
    }

    static string Format(int value) => value == 0 ? "" : value.ToString();
    static int Read(string text) => string.IsNullOrWhiteSpace(text) ? 0 :
        int.TryParse(text, out int n) && n > 0 ? n : -1;

    void Refresh()
    {
        var memory = MemoryState.Read();
        ResourcesText.Text = memory == null ? "Данные Windows недоступны" :
            $"Свободно ОЗУ  {memory.Available} МиБ   ·   Запас выделения  {memory.CommitFree} МиБ\nДоступно потоков CPU  {Environment.ProcessorCount}";
        Target.IsEnabled = Native.IsChecked != true;
        Options = new(Target.IsEnabled ? Read(Target.Text) : 0, Read(Threads.Text), Read(Limit.Text), !Target.IsEnabled);
        var plan = LaunchPlan.Calculate(memory, Options, Environment.ProcessorCount, virtualAlloc);
        ApplyButton.IsEnabled = plan.Error == null;
        PlanText.Text = plan.Error == null ? plan.Description + (plan.Reserve >= 0 ? $"  ·  резерв {plan.Reserve} МиБ" : "") : "";
        Warning.Text = plan.Error ?? plan.Warning ?? "";
    }
    void Apply(object sender, RoutedEventArgs e)
    {
        Refresh();
        if (ApplyButton.IsEnabled) DialogResult = true;
    }
}
