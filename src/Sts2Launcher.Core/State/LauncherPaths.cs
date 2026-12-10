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
    /// %LOCALAPPDATA%\Sts2Launcher (macOS: ~/Library/Application Support/Sts2Launcher), or a "data" folder next to the
    /// program when a portable.txt file sits beside it. On macOS "next to the program" means next to the .app bundle.
    /// </summary>
    public static LauncherPaths Default()
    {
        string appDir = PortableBaseDirectory(AppContext.BaseDirectory);
        if (File.Exists(Path.Combine(appDir, "portable.txt")))
        {
            return new LauncherPaths(Path.Combine(appDir, "data"));
        }
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new LauncherPaths(Path.Combine(local, "Sts2Launcher"));
    }

    /// <summary>For a program at X.app/Contents/MacOS, the folder holding X.app; otherwise the program's own folder.</summary>
    internal static string PortableBaseDirectory(string programDirectory)
    {
        var dir = new DirectoryInfo(Path.TrimEndingDirectorySeparator(programDirectory));
        if (dir.Name == "MacOS" && dir.Parent is { Name: "Contents", Parent: { } bundle }
            && bundle.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase) && bundle.Parent != null)
        {
            return bundle.Parent.FullName;
        }
        return programDirectory;
    }

    public string NewStagingDirectory()
    {
        string dir = Path.Combine(StagingDir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
