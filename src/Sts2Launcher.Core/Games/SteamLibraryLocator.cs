namespace Sts2Launcher.Core.Games;

public sealed record SteamGameLocation(string InstallDirectory, string? BuildId, string? BetaBranch);

/// <summary>Finds the Steam copy of the game through Steam's own library files.</summary>
public sealed class SteamLibraryLocator
{
    private readonly Func<string?> _steamRootProvider;

    public SteamLibraryLocator(Func<string?>? steamRootProvider = null)
    {
        _steamRootProvider = steamRootProvider ?? DefaultSteamRoot;
    }

    public string? SteamRoot => _steamRootProvider();

    public IReadOnlyList<SteamGameLocation> FindGame(int appId = GameConstants.SteamAppId)
    {
        string? steamRoot = _steamRootProvider();
        if (steamRoot == null || !Directory.Exists(steamRoot)) return [];

        var results = new List<SteamGameLocation>();
        foreach (string library in LibraryFolders(steamRoot))
        {
            string steamApps = Path.Combine(library, "steamapps");
            string manifest = Path.Combine(steamApps, $"appmanifest_{appId}.acf");
            if (!File.Exists(manifest)) continue;
            try
            {
                var state = Vdf.Parse(File.ReadAllText(manifest))["AppState"];
                string? installDir = state?.GetString("installdir");
                if (string.IsNullOrWhiteSpace(installDir)) continue;
                string full = Path.Combine(steamApps, "common", installDir);
                if (!Directory.Exists(full)) continue;
                string? beta = state?["UserConfig"]?.GetString("BetaKey")
                    ?? state?["MountedConfig"]?.GetString("BetaKey");
                results.Add(new SteamGameLocation(full, state?.GetString("buildid"), string.IsNullOrWhiteSpace(beta) ? null : beta));
            }
            catch (Exception exception) when (exception is FormatException or IOException or UnauthorizedAccessException)
            {
                // A damaged manifest in one library must not hide copies in the others.
            }
        }
        return results;
    }

    public static IReadOnlyList<string> LibraryFolders(string steamRoot)
    {
        var folders = new List<string> { steamRoot };
        string vdfPath = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdfPath)) return folders;
        try
        {
            var root = Vdf.Parse(File.ReadAllText(vdfPath));
            var libraries = root["libraryfolders"] ?? root["LibraryFolders"];
            if (libraries == null) return folders;
            foreach (var entry in libraries.Children.Values)
            {
                // Newer Steam: { "path" "D:\\SteamLibrary" ... }; older Steam: "1" "D:\\SteamLibrary".
                string? path = entry.Value ?? entry.GetString("path");
                if (!string.IsNullOrWhiteSpace(path) && !folders.Contains(path, StringComparer.OrdinalIgnoreCase))
                {
                    folders.Add(path);
                }
            }
        }
        catch (Exception exception) when (exception is FormatException or IOException)
        {
        }
        return folders;
    }

    /// <summary>Where Steam for Mac keeps its data, below the user's home folder.</summary>
    internal static string MacSteamRoot(string home) => Path.Combine(home, "Library", "Application Support", "Steam");

    private static string? DefaultSteamRoot()
    {
        if (GamePlatform.Current.IsMac)
        {
            string mac = MacSteamRoot(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            return Directory.Exists(mac) ? mac : null;
        }
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
                if (key?.GetValue("SteamPath") is string path && Directory.Exists(path))
                {
                    return Path.GetFullPath(path);
                }
            }
            catch (Exception)
            {
            }
            string fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
            return Directory.Exists(fallback) ? fallback : null;
        }
        return null;
    }
}
