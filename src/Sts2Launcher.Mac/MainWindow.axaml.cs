using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Sts2Launcher.App;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        // Keep the newest lines of the launch record and the AI conversation in view.
        FollowEnd(this.FindControl<TextBox>("LogBox")!);
        FollowEnd(this.FindControl<TextBox>("ConversationBox")!);
    }

    public void ShowNexusTab()
    {
        var tabs = this.FindControl<TabControl>("Tabs")!;
        tabs.SelectedItem = this.FindControl<TabItem>("NexusTab");
    }

    private static void FollowEnd(TextBox box) => box.TextChanged += (_, _) => box.CaretIndex = box.Text?.Length ?? 0;
}
