using System.IO;
using System.Windows;
using System.Windows.Threading;
using Sts2Launcher.Core;
using Sts2Launcher.Core.Nexus;
using Sts2Launcher.Core.State;
using Sts2Launcher.Core.Steam;

namespace Sts2Launcher.App;

public partial class App : Application
{
    private LauncherPaths? _paths;
    private SteamService? _steam;
    private readonly CancellationTokenSource _pipe = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        string? link = NxmProtocol.FindLink(e.Args);
        if (!NxmProtocol.ClaimSingleInstance())
        {
            // Another launcher is open: hand it the link (or ask it to come forward) instead of opening a second window,
            // which could overwrite its settings.
            if (NxmProtocol.SendToRunningInstance(link ?? NxmProtocol.ActivateMessage))
            {
                Shutdown(0);
                return;
            }
        }

        try
        {
            Appearance.Install(this);
            _paths = LauncherPaths.Default();
            var service = new LauncherService(_paths);
            var protector = new DpapiProtector();
            _steam = new SteamService(_paths, protector);
            var nexusKeys = new NexusKeyStore(Path.Combine(_paths.DataRoot, "nexus", "apikey.dat"), protector);
            var webDav = new Sts2Launcher.Core.WebDav.WebDavService(_paths, protector);
            var ai = new Sts2Launcher.Core.Llm.LlmSettingsStore(Path.Combine(_paths.DataRoot, "ai"), protector);
            var viewModel = new MainViewModel(service, _steam, nexusKeys, webDav, ai);
            var window = new MainWindow { DataContext = viewModel };
            Appearance.TrackTitleBar(window);
            MainWindow = window;
            window.Show();

            NxmProtocol.Listen(message => Dispatcher.InvokeAsync(() => OnForwarded(window, viewModel, message)), _pipe.Token);
            if (link != null) OnForwarded(window, viewModel, link);
        }
        catch (Exception exception)
        {
            WriteCrashLog(exception);
            MessageBox.Show("启动器无法启动：\n\n" + exception.Message, "杀戮尖塔 2 启动器", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static void OnForwarded(MainWindow window, MainViewModel viewModel, string message)
    {
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
        if (message == NxmProtocol.ActivateMessage) return;
        window.ShowNexusTab();
        _ = viewModel.Nexus.HandleNxmLink(message);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _pipe.Cancel();
        try
        {
            if (_steam is { } steam) Task.Run(() => steam.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(3));
        }
        catch (Exception)
        {
            // Closing anyway.
        }
        base.OnExit(e);
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        string? log = WriteCrashLog(e.Exception);
        Dialogs.Error($"发生了未处理的错误：\n\n{e.Exception.Message}" + (log == null ? "" : $"\n\n详细信息已写入：{log}"));
        e.Handled = true;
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
