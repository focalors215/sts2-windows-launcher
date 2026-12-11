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
        FollowCurrentPage(this.FindControl<TabControl>("Tabs")!);
    }

    public void ShowNexusTab()
    {
        var tabs = this.FindControl<TabControl>("Tabs")!;
        tabs.SelectedItem = this.FindControl<TabItem>("NexusTab");
    }

    /// <summary>
    /// Keeps the sidebar and <see cref="MainViewModel.CurrentPage"/> (a tab header) in step, in both directions.
    /// </summary>
    private void FollowCurrentPage(TabControl tabs)
    {
        tabs.SelectionChanged += (_, e) =>
        {
            // Lists inside the pages raise the same event; only the sidebar counts.
            if (e.Source != tabs || tabs.SelectedItem is not TabItem { Header: string page }) return;
            tabs.Classes.Set("home", page == "首页");
            if (DataContext is MainViewModel viewModel) viewModel.CurrentPage = page;
        };
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not MainViewModel viewModel) return;
            viewModel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(MainViewModel.CurrentPage)) return;
                tabs.SelectedItem = tabs.Items.OfType<TabItem>().FirstOrDefault(t => (t.Header as string) == viewModel.CurrentPage)
                    ?? tabs.SelectedItem;
            };
        };
    }

    private static void FollowEnd(TextBox box) => box.TextChanged += (_, _) => box.CaretIndex = box.Text?.Length ?? 0;
}
