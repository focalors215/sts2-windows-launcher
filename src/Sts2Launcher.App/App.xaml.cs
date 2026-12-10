using System.IO;
using System.Windows;
using System.Windows.Threading;
using Sts2Launcher.Core;
using Sts2Launcher.Core.State;

namespace Sts2Launcher.App;

public partial class App : Application
{
    private LauncherPaths? _paths;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        try
        {
            _paths = LauncherPaths.Default();
            var service = new LauncherService(_paths);
            var window = new MainWindow { DataContext = new MainViewModel(service) };
            MainWindow = window;
            window.Show();
        }
        catch (Exception exception)
        {
            WriteCrashLog(exception);
            MessageBox.Show("启动器无法启动：\n\n" + exception.Message, "杀戮尖塔 2 启动器", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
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
