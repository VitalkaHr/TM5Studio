using System.Windows;
namespace Studio;

public partial class HardwareWindow : Window
{
    public HardwareWindow(Hardware info)
    {
        InitializeComponent();
        DataContext = info;
    }
}
