namespace Sts2Launcher.Core.State;

/// <summary>Where the launcher keeps its own data.</summary>
public sealed class LauncherPaths
{
    public LauncherPaths(string dataRoot)
    {
        DataRoot = Path.GetFullPath(dataRoot);
    }

    public string DataRoot { get; }
    public string StateFile => Path.Combine(DataRoot, "launcher.json");
    public string GamesDir => Path.Combine(DataRoot, "games");
    public string ModsDir => Path.Combine(DataRoot, "mods");
    public string StagingDir => Path.Combine(DataRoot, "staging");
    public string LogsDir => Path.Combine(DataRoot, "logs");

    /// <summary>
    /// %LOCALAPPDATA%\Sts2Launcher, or a "data" folder next to the exe when a portable.txt file sits beside it.
    /// </summary>
    public static LauncherPaths Default()
    {
        string exeDir = AppContext.BaseDirectory;
        if (File.Exists(Path.Combine(exeDir, "portable.txt")))
        {
            return new LauncherPaths(Path.Combine(exeDir, "data"));
        }
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new LauncherPaths(Path.Combine(local, "Sts2Launcher"));
    }

    public string NewStagingDirectory()
    {
        string dir = Path.Combine(StagingDir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
