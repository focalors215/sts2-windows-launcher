using System.Windows;

namespace Sts2Launcher.App;

public partial class MainWindow : Window
{
    private const double SidebarCollapseWidth = 1000;
    private bool _sidebarAutoHidden;

    public MainWindow()
    {
        InitializeComponent();
        SizeChanged += OnSizeChanged;
    }

    /// <summary>Narrow windows hide the sidebar to give the page room, and bring it back when widened again.</summary>
    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel || !e.WidthChanged) return;
        if (e.NewSize.Width < SidebarCollapseWidth && e.PreviousSize.Width >= SidebarCollapseWidth && viewModel.SidebarVisible)
        {
            viewModel.SidebarVisible = false;
            _sidebarAutoHidden = true;
        }
        else if (e.NewSize.Width >= SidebarCollapseWidth && _sidebarAutoHidden)
        {
            _sidebarAutoHidden = false;
            viewModel.SidebarVisible = true;
        }
    }

    public void ShowNexusTab() => Tabs.SelectedItem = NexusTab;

    private void ConversationBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => ConversationBox.ScrollToEnd();
}
