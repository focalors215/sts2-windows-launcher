using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Sts2Launcher.App;

/// <summary>
/// Dialogs for the shared view models. They are written to block until answered (as on Windows), so each one runs a
/// nested message loop while it is open.
/// </summary>
public static class Dialogs
{
    private const string Title = "杀戮尖塔 2 启动器";

    private static Window? Owner =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow is { IsVisible: true } window
            ? window
            : null;

    public static void Error(string message) => Choose(message, ("好", true));

    public static void Info(string message) => Choose(message, ("好", true));

    public static bool Confirm(string message) => Choose(message, ("否", false), ("是", true)) == true;

    /// <summary>Yes / No / Cancel: true, false or null.</summary>
    public static bool? YesNoCancel(string message) => Choose(message, ("取消", null), ("否", false), ("是", true));

    /// <summary>A window showing a message, with the given buttons. The last button is the default one.</summary>
    internal static Window MessageWindow(string message, params (string Text, bool? Value)[] choices)
    {
        if (choices.Length == 0) choices = [("好", true)];
        var buttons = ButtonRow();
        var window = NewWindow(Title, new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 16,
            Children =
            {
                new ScrollViewer
                {
                    MaxHeight = 420,
                    Content = new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 420, MinWidth = 280 },
                },
                buttons,
            },
        });
        for (int i = 0; i < choices.Length; i++)
        {
            var (text, value) = choices[i];
            var button = new Button { Content = text, MinWidth = 76, IsDefault = i == choices.Length - 1, IsCancel = i == 0 };
            button.Click += (_, _) => window.Close(value);
            buttons.Children.Add(button);
        }
        return window;
    }

    private static bool? Choose(string message, params (string Text, bool? Value)[] choices) =>
        ShowModal<bool?>(MessageWindow(message, choices));

    /// <summary>Asks for one line of text. Returns null when cancelled or left empty.</summary>
    public static string? Prompt(string message, string initial = "")
    {
        var box = new TextBox { Text = initial, MinWidth = 340 };
        var panel = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 10,
            Children = { new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 340 }, box },
        };
        var window = NewForm(Title, panel, "确定", out var ok);
        ok.Click += (_, _) => window.Close(true);
        window.Opened += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        return ShowModal<bool?>(window) == true && !string.IsNullOrWhiteSpace(box.Text) ? box.Text.Trim() : null;
    }

    /// <summary>Yes / No / Cancel, worded with 是 / 否 / 取消: true, false or null.</summary>
    public static bool? Ask(string message) => YesNoCancel(message);

    public static string? SaveZip(string title, string fileName)
    {
        if (Owner is not { } owner) return null;
        var file = Wait(owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = fileName,
            DefaultExtension = "zip",
            FileTypeChoices = [new FilePickerFileType("ZIP 压缩包") { Patterns = ["*.zip"] }],
        }));
        return file?.TryGetLocalPath();
    }

    public static void OpenUrl(string url) => Open(url);

    public static string? PickZip(string title) => PickFile(title, new FilePickerFileType("ZIP 压缩包") { Patterns = ["*.zip"] });

    public static string? PickModFileOrZip() => PickFile("选择 MOD 压缩包或 MOD 文件",
        new FilePickerFileType("MOD") { Patterns = ["*.zip", "*.7z", "*.rar", "*.json", "*.dll", "*.pck"] },
        FilePickerFileTypes.All);

    public static string? PickFolder(string title)
    {
        if (Owner is not { } owner) return null;
        var folders = Wait(owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title }));
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    private static string? PickFile(string title, params FilePickerFileType[] types)
    {
        if (Owner is not { } owner) return null;
        var files = Wait(owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, FileTypeFilter = types }));
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public static void OpenFolder(string path)
    {
        // "open" on an application bundle would start it, so show bundles in Finder instead.
        if (path.TrimEnd('/').EndsWith(".app", StringComparison.OrdinalIgnoreCase))
        {
            RevealFile(path);
            return;
        }
        if (!Directory.Exists(path)) Directory.CreateDirectory(path);
        Open(path);
    }

    /// <summary>Shows a file selected in Finder.</summary>
    public static void RevealFile(string path) => Open("-R", path);

    private static void Open(params string[] arguments)
    {
        var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        Process.Start(start)?.Dispose();
    }

    /// <summary>Runs on the UI thread and waits.</summary>
    public static void OnUiThread(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Invoke(action);
    }

    /// <summary>Queues work for the UI thread.</summary>
    public static void PostToUiThread(Action action) => Dispatcher.UIThread.Post(action);

    /// <summary>Asks every button to check again whether it should be enabled.</summary>
    public static void RefreshCommands() => RelayCommand.RequeryAll();

    internal static Window NewWindow(string title, Control content) => new()
    {
        Title = title,
        Content = content,
        SizeToContent = SizeToContent.WidthAndHeight,
        CanResize = false,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
    };

    /// <summary>A window with the panel's fields followed by Cancel and a default button.</summary>
    internal static Window NewForm(string title, StackPanel panel, string okText, out Button ok)
    {
        ok = new Button { Content = okText, IsDefault = true, MinWidth = 76 };
        var cancel = new Button { Content = "取消", IsCancel = true, MinWidth = 76 };
        var buttons = ButtonRow();
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);
        var window = NewWindow(title, panel);
        cancel.Click += (_, _) => window.Close(false);
        return window;
    }

    private static StackPanel ButtonRow() => new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };

    /// <summary>Shows a window over the main window and returns what it was closed with.</summary>
    internal static T? ShowModal<T>(Window window)
    {
        if (Owner is { } owner) return Wait(window.ShowDialog<T?>(owner));
        // No main window to attach to (it is closing or not up yet): show it by itself and treat it as dismissed.
        var closed = new TaskCompletionSource<T?>();
        window.Closed += (_, _) => closed.TrySetResult(default);
        window.Show();
        return Wait(closed.Task);
    }

    private static T Wait<T>(Task<T> task)
    {
        if (!task.IsCompleted)
        {
            var frame = new DispatcherFrame();
            task.ContinueWith(_ => Dispatcher.UIThread.Post(() => frame.Continue = false), TaskScheduler.Default);
            Dispatcher.UIThread.PushFrame(frame);
        }
        return task.GetAwaiter().GetResult();
    }
}
