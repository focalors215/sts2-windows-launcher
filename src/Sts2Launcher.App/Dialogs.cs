using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Sts2Launcher.App;

/// <summary>Small wrappers around Windows dialogs so view models stay readable.</summary>
public static class Dialogs
{
    private const string Title = "杀戮尖塔 2 启动器";

    private static Window? Owner => Application.Current?.MainWindow;

    public static void Error(string message) => Show(message, MessageBoxButton.OK, MessageBoxImage.Error);

    public static void Info(string message) => Show(message, MessageBoxButton.OK, MessageBoxImage.Information);

    public static bool Confirm(string message) =>
        Show(message, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    private static MessageBoxResult Show(string message, MessageBoxButton buttons, MessageBoxImage image)
    {
        var owner = Owner;
        return owner is { IsLoaded: true }
            ? MessageBox.Show(owner, message, Title, buttons, image)
            : MessageBox.Show(message, Title, buttons, image);
    }

    public static string? PickZip(string title)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = "ZIP 压缩包 (*.zip)|*.zip" };
        return dialog.ShowDialog(Owner) == true ? dialog.FileName : null;
    }

    /// <summary>Yes / No / Cancel. Returns null for Cancel.</summary>
    public static bool? Ask(string message) => Show(message, MessageBoxButton.YesNoCancel, MessageBoxImage.Question) switch
    {
        MessageBoxResult.Yes => true,
        MessageBoxResult.No => false,
        _ => null,
    };

    public static string? SaveZip(string title, string fileName)
    {
        var dialog = new SaveFileDialog { Title = title, Filter = "ZIP 压缩包 (*.zip)|*.zip", FileName = fileName, DefaultExt = ".zip" };
        return dialog.ShowDialog(Owner) == true ? dialog.FileName : null;
    }

    public static void OpenUrl(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    public static string? PickModFileOrZip()
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择 MOD 压缩包或 MOD 文件",
            Filter = "MOD (*.zip;*.7z;*.rar;*.json;*.dll;*.pck)|*.zip;*.7z;*.rar;*.json;*.dll;*.pck|所有文件 (*.*)|*.*",
        };
        return dialog.ShowDialog(Owner) == true ? dialog.FileName : null;
    }

    public static string? PickFolder(string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        return dialog.ShowDialog(Owner) == true ? dialog.FolderName : null;
    }

    /// <summary>Yes / No / Cancel: true, false or null.</summary>
    public static bool? YesNoCancel(string message) => Show(message, MessageBoxButton.YesNoCancel, MessageBoxImage.Question) switch
    {
        MessageBoxResult.Yes => true,
        MessageBoxResult.No => false,
        _ => null,
    };

    /// <summary>Runs on the UI thread and waits.</summary>
    public static void OnUiThread(Action action) => Application.Current.Dispatcher.Invoke(action);

    /// <summary>Queues work for the UI thread.</summary>
    public static void PostToUiThread(Action action) => Application.Current?.Dispatcher.InvokeAsync(action);

    /// <summary>Asks every button to check again whether it should be enabled.</summary>
    public static void RefreshCommands() => PostToUiThread(System.Windows.Input.CommandManager.InvalidateRequerySuggested);

    /// <summary>Shows a file selected in Explorer.</summary>
    public static void RevealFile(string path) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false })?.Dispose();

    public static void OpenFolder(string path)
    {
        if (!System.IO.Directory.Exists(path)) System.IO.Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    /// <summary>Asks for one line of text. Returns null when cancelled or left empty.</summary>
    public static string? Prompt(string message, string initial = "")
    {
        var box = new TextBox { Text = initial, Margin = new Thickness(0, 8, 0, 12), MinWidth = 320 };
        var ok = new Button { Content = "确定", IsDefault = true, MinWidth = 80, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "取消", IsCancel = true, MinWidth = 80 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(box);
        panel.Children.Add(buttons);
        var window = new Window
        {
            Title = Title,
            Content = panel,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Owner,
        };
        ok.Click += (_, _) => window.DialogResult = true;
        window.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return window.ShowDialog() == true && !string.IsNullOrWhiteSpace(box.Text) ? box.Text.Trim() : null;
    }
}
