using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using SteamKit2;
using Sts2Launcher.Core;
using Sts2Launcher.Core.Games;
using Sts2Launcher.Core.IO;
using Sts2Launcher.Core.Launch;
using Sts2Launcher.Core.State;
using Sts2Launcher.Core.Steam;

namespace Sts2Launcher.Core.Tests;

internal static class MacFiles
{
    public const string Executable = "Slay the Spire 2";

    /// <summary>A synthetic macOS install: a folder holding SlayTheSpire2.app, as Steam lays it out.</summary>
    public static string Game(string dir, string executable = Executable, string version = "v0.113.1")
    {
        string contents = Path.Combine(dir, GameConstants.MacAppName, "Contents");
        string macOs = Directory.CreateDirectory(Path.Combine(contents, "MacOS")).FullName;
        string resources = Directory.CreateDirectory(Path.Combine(contents, "Resources")).FullName;
        string data = Directory.CreateDirectory(Path.Combine(resources, "data_sts2_macos_arm64")).FullName;
        File.WriteAllText(Path.Combine(contents, "Info.plist"), $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0"><dict>
              <key>CFBundleName</key><string>Slay the Spire 2</string>
              <key>CFBundleExecutable</key><string>{executable}</string>
            </dict></plist>
            """);
        File.WriteAllText(Path.Combine(macOs, executable), "mach-o");
        File.WriteAllText(Path.Combine(resources, executable + ".pck"), "pck");
        File.WriteAllText(Path.Combine(data, GameConstants.MainAssemblyName), "dll-" + version);
        File.WriteAllText(Path.Combine(resources, GameConstants.ReleaseInfoName),
            JsonSerializer.Serialize(new { commit = "abc", version, branch = "public" }));
        return dir;
    }
}

public sealed class MacGameTests : IDisposable
{
    private readonly IDisposable _mac = GamePlatform.Use(GamePlatform.MacOS);
    private readonly TempDir _temp = new();

    public void Dispose()
    {
        _temp.Dispose();
        _mac.Dispose();
    }

    [Fact]
    public void InspectsSteamStyleFolderAndTheBundleItself()
    {
        string game = MacFiles.Game(_temp.Sub("Slay the Spire 2"));

        foreach (string dir in new[] { game, Path.Combine(game, GameConstants.MacAppName) })
        {
            var inspection = GameInspector.Inspect(dir);
            Assert.Empty(inspection.Problems);
            Assert.Equal("v0.113.1", inspection.Version);
            Assert.NotNull(inspection.MainAssemblySha256);
        }
    }

    [Fact]
    public void ExecutableNameComesFromInfoPlist()
    {
        string game = MacFiles.Game(_temp.Sub("game"), executable: "SomethingElse");

        var layout = GameLayout.Of(game);

        Assert.Equal(Path.Combine(game, GameConstants.MacAppName, "Contents", "MacOS", "SomethingElse"), layout.Executable);
        Assert.Empty(GameInspector.Inspect(game).Problems);
    }

    [Fact]
    public void PlistCannotPointTheLauncherAtAnotherProgram()
    {
        string game = MacFiles.Game(_temp.Sub("game"));
        string plist = Path.Combine(game, GameConstants.MacAppName, "Contents", "Info.plist");
        File.WriteAllText(plist, File.ReadAllText(plist).Replace($"<string>{MacFiles.Executable}</string></dict>", "")
            .Replace($"<key>CFBundleExecutable</key><string>{MacFiles.Executable}</string>",
                "<key>CFBundleExecutable</key><string>../../../../bin/sh</string>"));

        Assert.EndsWith(Path.Combine("Contents", "MacOS", MacFiles.Executable), GameLayout.Of(game).Executable);
    }

    [Fact]
    public void RejectsWindowsCopyOnMacAndMacCopyOnWindows()
    {
        string windows = TestFiles.Game(_temp.Sub("win"));
        string mac = MacFiles.Game(_temp.Sub("mac"));

        Assert.Contains(GameInspector.Inspect(windows).Problems, p => p.Contains("Windows 版游戏"));
        using (GamePlatform.Use(GamePlatform.Windows))
        {
            Assert.Contains(GameInspector.Inspect(mac).Problems, p => p.Contains("macOS 版游戏"));
        }
    }

    [Fact]
    public void ReportsMissingFilesByTheirMacNames()
    {
        var problems = GameInspector.Inspect(_temp.Sub("empty")).Problems;

        Assert.Contains(problems, p => p.Contains(GameConstants.MacAppName) && p.Contains("sts2.dll"));
        Assert.DoesNotContain(problems, p => p.Contains(".exe"));
    }

    [Fact]
    public void LaunchRunsTheBundleExecutableWithModsBesideIt()
    {
        var paths = new LauncherPaths(_temp.Sub("data"));
        var environment = new RecordingEnvironment(_temp.Sub("userdata"));
        var service = new LauncherService(paths, new SteamLibraryLocator(() => null), environment);
        var game = service.AddGame(service.Games.FromFolder(MacFiles.Game(_temp.Sub("game"))));
        service.Mods.Import(TestFiles.Mod(_temp.Sub("alpha"), "alpha"), replaceExisting: false);
        var profile = service.SelectedProfile;
        service.SetModEnabled(profile, "alpha", true);

        service.Launch(profile);

        string macOs = Path.Combine(game.Directory, GameConstants.MacAppName, "Contents", "MacOS");
        Assert.Equal(Path.Combine(macOs, MacFiles.Executable), environment.Started!.FileName);
        Assert.Equal(macOs, environment.Started.WorkingDirectory);
        // No rendering driver by default on macOS; Steam is always off.
        Assert.Equal("--force-steam off", environment.Started.Arguments);
        Assert.True(File.Exists(Path.Combine(macOs, "mods", ModDeployer.ManagedDirName, "000_alpha", "alpha.dll")));
        if (!OperatingSystem.IsWindows())
        {
            Assert.True(File.GetUnixFileMode(environment.Started.FileName).HasFlag(UnixFileMode.UserExecute));
        }
    }

    [Fact]
    public void NewProfilesLeaveTheRendererToTheGame()
    {
        var service = new LauncherService(new LauncherPaths(_temp.Sub("data")), new SteamLibraryLocator(() => null));

        Assert.Equal("", service.SelectedProfile.RenderingDriver);
        Assert.Equal("", service.CreateProfile("second").RenderingDriver);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportsZipOfTheFolderOrOfTheBundle(bool bundleAtTopLevel)
    {
        string source = MacFiles.Game(_temp.Sub("source", "Slay the Spire 2"));
        string zip = Path.Combine(_temp.Path, "game.zip");
        string top = bundleAtTopLevel ? source : _temp.Sub("source");
        ZipFile.CreateFromDirectory(top, zip);
        var importer = new GameImporter(new LauncherPaths(_temp.Sub("data")));

        var record = importer.ImportZip(zip);

        var layout = GameLayout.Of(record.Directory);
        Assert.True(File.Exists(layout.Executable));
        Assert.Equal("v0.113.1", record.Version);
        if (!OperatingSystem.IsWindows()) Assert.True(File.GetUnixFileMode(layout.Executable).HasFlag(UnixFileMode.UserExecute));
    }

    [Fact]
    public void FindsTheSteamForMacInstall()
    {
        string home = _temp.Sub("home");
        string steam = SteamLibraryLocator.MacSteamRoot(home);
        string steamApps = Directory.CreateDirectory(Path.Combine(steam, "steamapps")).FullName;
        File.WriteAllText(Path.Combine(steamApps, $"appmanifest_{GameConstants.SteamAppId}.acf"),
            "\"AppState\" { \"installdir\" \"Slay the Spire 2\" \"buildid\" \"1\" }");
        MacFiles.Game(Path.Combine(steamApps, "common", "Slay the Spire 2"));
        var service = new LauncherService(new LauncherPaths(_temp.Sub("data")), new SteamLibraryLocator(() => steam));

        Assert.Equal(1, service.AddSteamGames());
        Assert.EndsWith(Path.Combine("Library", "Application Support", "Steam", "steamapps", "common", "Slay the Spire 2"),
            service.State.Games[0].Directory);
    }

    [Fact]
    public void DownloadsTheMacDepot()
    {
        var root = new KeyValue("appinfo");
        var depots = new KeyValue("depots");
        root.Children.Add(depots);
        foreach (var (id, os, manifest) in new[] { ("2868841", "windows", "11"), ("2868842", "macos", "22") })
        {
            var depot = new KeyValue(id);
            var config = new KeyValue("config");
            config.Children.Add(new KeyValue("oslist", os));
            var manifests = new KeyValue("manifests");
            manifests.Children.Add(new KeyValue("public", manifest));
            depot.Children.Add(config);
            depot.Children.Add(manifests);
            depots.Children.Add(depot);
        }
        var branches = new KeyValue("branches");
        branches.Children.Add(new KeyValue("public"));
        depots.Children.Add(branches);

        var app = SteamAppInfo.Parse(GameConstants.SteamAppId, root, GamePlatform.Current.SteamDepotId);
        Assert.Equal(2868842u, app.DepotId);
        Assert.Equal(22ul, app.FindBranch("public")!.ManifestId);

        // If Steam renumbers the depot, the one tagged for macOS is still found.
        Assert.Equal(2868842u, SteamAppInfo.Parse(GameConstants.SteamAppId, root, preferredDepotId: 1).DepotId);
    }

    private sealed class RecordingEnvironment(string userDataDir) : ILaunchEnvironment
    {
        public string UserDataDir => userDataDir;
        public System.Diagnostics.ProcessStartInfo? Started { get; private set; }
        public bool IsGameRunning() => false;
        public IReadOnlyList<string> FindSettingsFiles() => [];
        public void Start(System.Diagnostics.ProcessStartInfo startInfo) => Started = startInfo;
    }
}

/// <summary>Links inside archives. They only exist on macOS and Linux, so these do nothing on Windows.</summary>
public sealed class ZipLinkTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void DeletesFoldersHoldingLinksToTheirNeighbours()
    {
        if (OperatingSystem.IsWindows()) return;
        string root = _temp.Sub("tree");
        // File systems list entries by name, by age or at random, so vary both: some folder must come before its link.
        for (int i = 0; i < 20; i++)
        {
            string real = $"{(i % 2 == 0 ? 'a' : 'z')}{i}-real";
            string link = Path.Combine(root, $"{(i % 2 == 0 ? 'z' : 'a')}{i}-link");
            if (i % 4 < 2) Directory.CreateDirectory(Path.Combine(root, real));
            Directory.CreateSymbolicLink(link, real);
            Directory.CreateDirectory(Path.Combine(root, real));
        }

        Sts2Launcher.Core.IO.FileUtil.DeleteDirectory(root);

        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void KeepsLinksThatStayInside()
    {
        if (OperatingSystem.IsWindows()) return;
        string zip = Zip(("lib/Versions/A/binary", "data", false), ("lib/Versions/Current", "A", true),
            ("lib/binary", "Versions/Current/binary", true));
        string target = _temp.Sub("out");

        // "lib/binary" goes through another link, which is refused: frameworks that need it must be installed by Steam.
        Assert.Throws<InvalidDataException>(() => SafeZip.Extract(zip, target, SafeZip.Limits.Game));

        string simple = Zip(("lib/Versions/A/binary", "data", false), ("lib/Versions/Current", "A", true));
        string out2 = _temp.Sub("out2");
        SafeZip.Extract(simple, out2, SafeZip.Limits.Game);
        Assert.Equal("data", File.ReadAllText(Path.Combine(out2, "lib", "Versions", "Current", "binary")));
    }

    [Theory]
    [InlineData("../../outside")]
    [InlineData("/etc/hosts")]
    public void RefusesLinksThatLeaveTheFolder(string linkTarget)
    {
        if (OperatingSystem.IsWindows()) return;
        string zip = Zip(("a/link", linkTarget, true));

        Assert.Throws<InvalidDataException>(() => SafeZip.Extract(zip, _temp.Sub("out"), SafeZip.Limits.Game));
    }

    [Fact]
    public void RefusesAChainOfLinksThatClimbsOut()
    {
        if (OperatingSystem.IsWindows()) return;
        // "here" points at its own folder, so "here/.." is textually inside but really one level higher.
        string zip = Zip(("here", ".", true), ("up", "here/..", true));
        string target = _temp.Sub("out");

        Assert.Throws<InvalidDataException>(() => SafeZip.Extract(zip, target, SafeZip.Limits.Game));
        Assert.Null(new FileInfo(Path.Combine(target, "up")).LinkTarget);
    }

    [Fact]
    public void DeletingAFolderWithLinksLeavesTheirTargetsAlone()
    {
        if (OperatingSystem.IsWindows()) return;
        string keep = Path.Combine(_temp.Sub("keep"), "file");
        File.WriteAllText(keep, "x");
        string doomed = _temp.Sub("doomed");
        File.CreateSymbolicLink(Path.Combine(doomed, "link"), keep);
        File.CreateSymbolicLink(Path.Combine(doomed, "dangling"), "nowhere");

        FileUtil.DeleteDirectory(doomed);

        Assert.False(Directory.Exists(doomed));
        Assert.True(File.Exists(keep));
    }

    private string Zip(params (string Name, string Content, bool IsLink)[] entries)
    {
        string path = Path.Combine(_temp.Path, Guid.NewGuid().ToString("N") + ".zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content, isLink) in entries)
        {
            var entry = zip.CreateEntry(name);
            entry.ExternalAttributes = unchecked((isLink ? 0xA1ED : 0x81A4) << 16);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(content);
        }
        return path;
    }
}

public sealed class KeychainProtectorTests
{
    private sealed class MemoryKeys : IKeyStorage
    {
        public byte[]? Key;
        public byte[]? Read() => Key;
        public void Add(byte[] key) => Key = key.ToArray();
    }

    [Fact]
    public void RoundTripsAndSurvivesARestart()
    {
        var keys = new MemoryKeys();
        byte[] secret = "refresh-token"u8.ToArray();

        byte[] stored = new KeychainProtector(keys).Protect(secret);

        Assert.Equal(32, keys.Key!.Length);
        Assert.Equal(-1, stored.AsSpan().IndexOf(secret));
        Assert.Equal(secret, new KeychainProtector(keys).Unprotect(stored));
    }

    [Fact]
    public void RefusesTamperedDataAndAnotherUsersKey()
    {
        var keys = new MemoryKeys();
        var protector = new KeychainProtector(keys);
        byte[] stored = protector.Protect("secret"u8.ToArray());

        byte[] tampered = stored.ToArray();
        tampered[^1] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(tampered));
        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect([1, 2, 3]));
        Assert.ThrowsAny<CryptographicException>(() => new KeychainProtector(new MemoryKeys()).Unprotect(stored));
        var other = new MemoryKeys();
        new KeychainProtector(other).Protect([1]);
        Assert.ThrowsAny<CryptographicException>(() => new KeychainProtector(other).Unprotect(stored));
    }

    /// <summary>Uses the real keychain, so it only runs on the disposable macOS CI machines.</summary>
    [Fact]
    public void RealKeychainStoresTheKey()
    {
        if (!OperatingSystem.IsMacOS() || Environment.GetEnvironmentVariable("CI") != "true") return;
        var keychain = new MacKeychain("Sts2Launcher.Tests." + Guid.NewGuid().ToString("N"));
        Assert.Null(keychain.Read());

        byte[] stored = new KeychainProtector(keychain).Protect("secret"u8.ToArray());

        Assert.Equal("secret"u8.ToArray(), new KeychainProtector(keychain).Unprotect(stored));
    }
}

public sealed class MacPathTests
{
    [Fact]
    public void PortableDataSitsNextToTheAppBundle()
    {
        if (OperatingSystem.IsWindows()) return;
        Assert.Equal("/Users/me/Tools", LauncherPaths.PortableBaseDirectory("/Users/me/Tools/Launcher.app/Contents/MacOS/"));
        Assert.Equal("/opt/launcher/", LauncherPaths.PortableBaseDirectory("/opt/launcher/"));
    }
}
