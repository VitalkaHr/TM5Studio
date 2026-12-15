using System.Windows;
namespace Studio;

public partial class HardwareWindow : Window
{
    public HardwareWindow(Hardware info)
    {
        InitializeComponent();
        WindowFit.Attach(this, 670, 320);
        DataContext = info;
    }
}
