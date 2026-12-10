using System.Runtime.InteropServices;
using System.Xml;
using System.Xml.Linq;

namespace Sts2Launcher.Core.Games;

/// <summary>
/// Where the pieces of one game copy are. A Windows copy is a flat folder with the exe in it. A macOS copy is an
/// application bundle; the game folder is either the bundle itself or the folder holding it (as Steam installs it):
/// <code>
/// SlayTheSpire2.app/Contents/MacOS/&lt;executable&gt;
/// SlayTheSpire2.app/Contents/MacOS/mods/
/// SlayTheSpire2.app/Contents/Resources/*.pck, release_info.json, data_sts2_macos_&lt;arch&gt;/sts2.dll
/// </code>
/// The macOS names are read from the bundle where possible instead of being assumed.
/// </summary>
public sealed class GameLayout
{
    private GameLayout()
    {
    }

    public string Directory { get; private init; } = "";

    /// <summary>The .app bundle, or null for a Windows copy.</summary>
    public string? AppBundle { get; private init; }

    public bool IsMacApp => AppBundle != null;

    /// <summary>The program to start.</summary>
    public string Executable { get; private init; } = "";

    /// <summary>The folder the game loads local MODs from: "mods" next to the executable.</summary>
    public string ModsDir => Path.Combine(Path.GetDirectoryName(Executable)!, GameConstants.ModsDirName);

    public string PckPath { get; private init; } = "";

    /// <summary>The game's main assembly (may not exist if the copy is incomplete).</summary>
    public string MainAssembly { get; private init; } = "";

    public string ReleaseInfoPath { get; private init; } = "";

    /// <summary>
    /// Looks at what is in the folder. An empty or unrecognisable folder is described in the current platform's layout,
    /// so that "missing file" messages name the right files.
    /// </summary>
    public static GameLayout Of(string directory)
    {
        bool hasWindowsExe = File.Exists(Path.Combine(directory, GameConstants.ExeName));
        string? bundle = FindAppBundle(directory);
        if (bundle != null && !hasWindowsExe) return Mac(directory, bundle);
        if (!hasWindowsExe && GamePlatform.Current.IsMac) return Mac(directory, Path.Combine(directory, GameConstants.MacAppName));
        return Windows(directory);
    }

    /// <summary>The game's .app bundle: the folder itself, or one directly inside it.</summary>
    public static string? FindAppBundle(string directory)
    {
        if (IsGameBundle(directory)) return Path.TrimEndingDirectorySeparator(directory);
        if (!System.IO.Directory.Exists(directory)) return null;
        string preferred = Path.Combine(directory, GameConstants.MacAppName);
        if (IsGameBundle(preferred)) return preferred;
        try
        {
            return System.IO.Directory.EnumerateDirectories(directory, "*.app")
                .Order(StringComparer.Ordinal)
                .FirstOrDefault(IsGameBundle);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A bundle that holds this game, as opposed to any other application.</summary>
    private static bool IsGameBundle(string path)
    {
        string trimmed = Path.TrimEndingDirectorySeparator(path);
        if (!trimmed.EndsWith(".app", StringComparison.OrdinalIgnoreCase)) return false;
        if (!System.IO.Directory.Exists(Path.Combine(trimmed, "Contents"))) return false;
        if (Path.GetFileName(trimmed).Equals(GameConstants.MacAppName, StringComparison.OrdinalIgnoreCase)) return true;
        return DataDirs(trimmed).Any();
    }

    private static GameLayout Windows(string directory) => new()
    {
        Directory = directory,
        Executable = Path.Combine(directory, GameConstants.ExeName),
        PckPath = Path.Combine(directory, GameConstants.PckName),
        MainAssembly = Path.Combine(directory, GameConstants.DataDirName, GameConstants.MainAssemblyName),
        ReleaseInfoPath = Path.Combine(directory, GameConstants.ReleaseInfoName),
    };

    private static GameLayout Mac(string directory, string bundle)
    {
        string macOs = Path.Combine(bundle, "Contents", "MacOS");
        string resources = Path.Combine(bundle, "Contents", "Resources");
        string executableName = BundleExecutableName(bundle) ?? GameConstants.MacExecutableName;

        string pck = Path.Combine(resources, Path.GetFileNameWithoutExtension(executableName) + ".pck");
        if (!File.Exists(pck) && System.IO.Directory.Exists(resources))
        {
            pck = System.IO.Directory.EnumerateFiles(resources, "*.pck").Order(StringComparer.Ordinal).FirstOrDefault() ?? pck;
        }

        string arch = RuntimeInformation.OSArchitecture == Architecture.X64 ? "x86_64" : "arm64";
        string assembly = DataDirs(bundle)
            .OrderByDescending(d => d.EndsWith(arch, StringComparison.Ordinal))
            .Select(d => Path.Combine(d, GameConstants.MainAssemblyName))
            .FirstOrDefault(File.Exists)
            ?? Path.Combine(resources, GameConstants.MacDataDirPrefix + arch, GameConstants.MainAssemblyName);

        string releaseInfo = Path.Combine(resources, GameConstants.ReleaseInfoName);
        string besideExecutable = Path.Combine(macOs, GameConstants.ReleaseInfoName);
        if (!File.Exists(releaseInfo) && File.Exists(besideExecutable)) releaseInfo = besideExecutable;

        return new GameLayout
        {
            Directory = directory,
            AppBundle = bundle,
            Executable = Path.Combine(macOs, executableName),
            PckPath = pck,
            MainAssembly = assembly,
            ReleaseInfoPath = releaseInfo,
        };
    }

    /// <summary>The data_sts2_* folders inside a bundle (one per processor architecture).</summary>
    private static IEnumerable<string> DataDirs(string bundle)
    {
        foreach (string parent in new[] { "Resources", "MacOS" })
        {
            string dir = Path.Combine(bundle, "Contents", parent);
            if (!System.IO.Directory.Exists(dir)) continue;
            foreach (string data in System.IO.Directory.EnumerateDirectories(dir, GameConstants.DataDirPrefix + "*").Order(StringComparer.Ordinal))
            {
                yield return data;
            }
        }
    }

    /// <summary>CFBundleExecutable from Info.plist, when it is an XML property list and names a plain file.</summary>
    private static string? BundleExecutableName(string bundle)
    {
        string plist = Path.Combine(bundle, "Contents", "Info.plist");
        if (!File.Exists(plist)) return null;
        try
        {
            // The DOCTYPE in a plist points at apple.com; it is skipped, never fetched.
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
            using var reader = XmlReader.Create(plist, settings);
            var key = XDocument.Load(reader).Root?.Element("dict")?.Elements("key")
                .FirstOrDefault(k => k.Value == "CFBundleExecutable");
            string? name = (key?.ElementsAfterSelf().FirstOrDefault())?.Value.Trim();
            return !string.IsNullOrEmpty(name) && name == Path.GetFileName(name) && name is not ("." or "..") ? name : null;
        }
        catch (Exception exception) when (exception is XmlException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Makes sure the program can be run; copies extracted from a zip can lose the permission.</summary>
    public void EnsureExecutable()
    {
        if (!IsMacApp || OperatingSystem.IsWindows() || !File.Exists(Executable)) return;
        const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        var mode = File.GetUnixFileMode(Executable);
        if ((mode & UnixFileMode.UserExecute) == 0) File.SetUnixFileMode(Executable, mode | execute);
    }
}
