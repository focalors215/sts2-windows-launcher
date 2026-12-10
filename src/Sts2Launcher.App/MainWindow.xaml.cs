using System.Windows;

namespace Sts2Launcher.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    public void ShowNexusTab() => Tabs.SelectedItem = NexusTab;
}
