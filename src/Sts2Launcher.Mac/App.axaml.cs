using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Sts2Launcher.Core;
using Sts2Launcher.Core.IO;
using Sts2Launcher.Core.Llm;
using Sts2Launcher.Core.Nexus;
using Sts2Launcher.Core.State;
using Sts2Launcher.Core.Steam;
using Sts2Launcher.Core.WebDav;

namespace Sts2Launcher.App;

public sealed class App : Application
{
    private LauncherPaths? _paths;
    private SteamService? _steam;
    private MainWindow? _window;
    private MainViewModel? _viewModel;
    private string? _pendingLink;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Start(desktop);
        }
        base.OnFrameworkInitializationCompleted();
    }

    private void Start(IClassicDesktopStyleApplicationLifetime desktop)
    {
        // Buttons re-check whether they are enabled after any click or key press, as the Windows app does.
        InputElement.PointerReleasedEvent.AddClassHandler<TopLevel>((_, _) => RelayCommand.RequeryAll(), RoutingStrategies.Bubble, handledEventsToo: true);
        InputElement.KeyUpEvent.AddClassHandler<TopLevel>((_, _) => RelayCommand.RequeryAll(), RoutingStrategies.Bubble, handledEventsToo: true);

        // macOS delivers nxm:// links as an event, both when starting the app and while it is running.
        if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
        {
            activatable.Activated += (_, e) =>
            {
                if (e is ProtocolActivatedEventArgs protocol) OpenLink(protocol.Uri.OriginalString);
            };
        }

        try
        {
            _paths = LauncherPaths.Default();
            var service = new LauncherService(_paths);
            var protector = new KeychainProtector();
            _steam = new SteamService(_paths, protector);
            var nexusKeys = new NexusKeyStore(Path.Combine(_paths.DataRoot, "nexus", "apikey.dat"), protector);
            var webDav = new WebDavService(_paths, protector);
            var ai = new LlmSettingsStore(Path.Combine(_paths.DataRoot, "ai"), protector);
            _viewModel = new MainViewModel(service, _steam, nexusKeys, webDav, ai);
            WatchForCommandChanges(_viewModel, _viewModel.Steam, _viewModel.Workshop, _viewModel.Nexus, _viewModel.Saves, _viewModel.Logs,
                _viewModel.Wizard);
            _window = new MainWindow { DataContext = _viewModel };
            desktop.MainWindow = _window;
        }
        catch (Exception exception)
        {
            WriteCrashLog(exception);
            desktop.MainWindow = Dialogs.MessageWindow("启动器无法启动：\n\n" + exception.Message);
            return;
        }

        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            e.Handled = true;
            string? log = WriteCrashLog(e.Exception);
            Dispatcher.UIThread.Post(() =>
                Dialogs.Error($"发生了未处理的错误：\n\n{e.Exception.Message}" + (log == null ? "" : $"\n\n详细信息已写入：{log}")));
        };
        desktop.Exit += (_, _) => Shutdown();

        string? link = NxmProtocol.FindLink(desktop.Args ?? []) ?? _pendingLink;
        if (link != null) Dispatcher.UIThread.Post(() => OpenLink(link));
    }

    private void OpenLink(string link)
    {
        if (!link.StartsWith("nxm://", StringComparison.OrdinalIgnoreCase)) return;
        if (_window == null || _viewModel == null)
        {
            _pendingLink = link;
            return;
        }
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        _window.ShowNexusTab();
        _ = _viewModel.Nexus.HandleNxmLink(link);
    }

    private static void WatchForCommandChanges(params INotifyPropertyChanged[] viewModels)
    {
        foreach (var viewModel in viewModels) viewModel.PropertyChanged += (_, _) => RelayCommand.RequeryAll();
    }

    private void Shutdown()
    {
        try
        {
            if (_steam is { } steam) Task.Run(() => steam.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(3));
        }
        catch (Exception)
        {
            // Closing anyway.
        }
    }

    private string? WriteCrashLog(Exception exception)
    {
        try
        {
            string dir = (_paths ?? LauncherPaths.Default()).LogsDir;
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, $"error-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            File.WriteAllText(file, exception.ToString());
            return file;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
