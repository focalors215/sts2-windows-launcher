using Sts2Launcher.Core.Games;
using Sts2Launcher.Core.State;

namespace Sts2Launcher.Core.Tests;

public class VdfTests
{
    [Fact]
    public void ParsesNestedObjectsCommentsAndEscapes()
    {
        var root = Vdf.Parse("""
            // comment
            "AppState"
            {
                "appid"  "2868840"
                "installdir" "Slay the Spire 2"
                "UserConfig" { "BetaKey" "public-beta" }
                "path" "D:\\Games"
            }
            """);
        var state = root["AppState"]!;
        Assert.Equal("2868840", state.GetString("appid"));
        Assert.Equal("Slay the Spire 2", state.GetString("installdir"));
        Assert.Equal("public-beta", state["UserConfig"]!.GetString("betakey"));
        Assert.Equal(@"D:\Games", state.GetString("path"));
    }

    [Fact]
    public void RejectsUnterminatedObject()
    {
        Assert.Throws<FormatException>(() => Vdf.Parse("\"a\" { \"b\" \"c\""));
    }
}

public class SteamLibraryLocatorTests
{
    [Fact]
    public void FindsGameInSecondaryLibrary()
    {
        using var temp = new TempDir();
        string steam = temp.Sub("Steam");
        string library = temp.Sub("Library2");
        temp.Sub("Steam", "steamapps");
        File.WriteAllText(Path.Combine(steam, "steamapps", "libraryfolders.vdf"), $$"""
            "libraryfolders"
            {
                "0" { "path" "{{steam.Replace("\\", "\\\\")}}" }
                "1" { "path" "{{library.Replace("\\", "\\\\")}}" }
            }
            """);
        string apps = temp.Sub("Library2", "steamapps");
        File.WriteAllText(Path.Combine(apps, "appmanifest_2868840.acf"), """
            "AppState" { "appid" "2868840" "installdir" "Slay the Spire 2" "buildid" "26909018"
              "UserConfig" { "BetaKey" "public-beta" } }
            """);
        string gameDir = TestFiles.Game(Path.Combine(apps, "common", "Slay the Spire 2"));

        var found = new SteamLibraryLocator(() => steam).FindGame();

        var location = Assert.Single(found);
        Assert.Equal(gameDir, location.InstallDirectory);
        Assert.Equal("26909018", location.BuildId);
        Assert.Equal("public-beta", location.BetaBranch);
    }

    [Fact]
    public void ReturnsNothingWithoutSteam()
    {
        Assert.Empty(new SteamLibraryLocator(() => null).FindGame());
    }
}

public class GameInspectorTests
{
    [Fact]
    public void AcceptsCompleteGameAndReadsVersion()
    {
        using var temp = new TempDir();
        var result = GameInspector.Inspect(TestFiles.Game(temp.Sub("g"), "v0.114.0"));
        Assert.True(result.IsValid);
        Assert.Equal("v0.114.0", result.Version);
        Assert.Equal(64, result.MainAssemblySha256!.Length);
    }

    [Fact]
    public void RejectsAndroidBodyWithExplanation()
    {
        using var temp = new TempDir();
        string dir = temp.Sub("android");
        File.WriteAllText(Path.Combine(dir, GameConstants.AndroidBodyManifestName), "{}");
        File.WriteAllText(Path.Combine(dir, GameConstants.PckName), "pck");

        var result = GameInspector.Inspect(dir);

        Assert.False(result.IsValid);
        Assert.Contains(result.Problems, p => p.Contains("安卓"));
    }
}

public class GameImporterTests
{
    [Fact]
    public void ImportsZipWrappedInFolderAndMarksSteamAppId()
    {
        using var temp = new TempDir();
        TestFiles.Game(Path.Combine(temp.Sub("src"), "SlayTheSpire2"));
        string zip = TestFiles.Zip(Path.Combine(temp.Path, "src"), Path.Combine(temp.Path, "game.zip"));
        var paths = new LauncherPaths(temp.Sub("data"));

        var record = new GameImporter(paths).ImportZip(zip);

        Assert.Equal(GameSource.Imported, record.Source);
        Assert.Equal("v0.113.1", record.Version);
        Assert.True(File.Exists(Path.Combine(record.Directory, GameConstants.ExeName)));
        Assert.Equal("2868840", File.ReadAllText(Path.Combine(record.Directory, "steam_appid.txt")));
        Assert.Empty(Directory.GetDirectories(paths.StagingDir));
    }

    [Fact]
    public void RejectsPathTraversalInZip()
    {
        using var temp = new TempDir();
        string zip = TestFiles.ZipWithEntry(Path.Combine(temp.Path, "evil.zip"), "../escape.txt", "x");
        var paths = new LauncherPaths(temp.Sub("data"));

        Assert.Throws<GameImportException>(() => new GameImporter(paths).ImportZip(zip));
        Assert.False(File.Exists(Path.Combine(paths.DataRoot, "staging", "escape.txt")));
        Assert.False(File.Exists(Path.Combine(paths.DataRoot, "escape.txt")));
    }

    [Fact]
    public void RejectsAndroidBodyZip()
    {
        using var temp = new TempDir();
        string src = temp.Sub("src");
        File.WriteAllText(Path.Combine(src, GameConstants.AndroidBodyManifestName), "{}");
        File.WriteAllText(Path.Combine(src, GameConstants.PckName), "pck");
        string zip = TestFiles.Zip(src, Path.Combine(temp.Path, "body.zip"));
        var paths = new LauncherPaths(temp.Sub("data"));

        var error = Assert.Throws<GameImportException>(() => new GameImporter(paths).ImportZip(zip));
        Assert.Contains("安卓", error.Message);
        Assert.False(Directory.Exists(paths.GamesDir) && Directory.GetDirectories(paths.GamesDir).Length > 0);
    }

    [Fact]
    public void NeverDeletesFolderGames()
    {
        using var temp = new TempDir();
        string dir = TestFiles.Game(temp.Sub("mine"));
        var importer = new GameImporter(new LauncherPaths(temp.Sub("data")));
        var record = importer.FromFolder(dir);

        importer.DeleteFilesIfOwned(record);

        Assert.True(File.Exists(Path.Combine(dir, GameConstants.ExeName)));
    }
}

public class GameVersionTests
{
    [Theory]
    [InlineData("v0.113.1", "v0.113.0", 1)]
    [InlineData("0.113", "v0.113.0", 0)]
    [InlineData("v0.99.9", "v0.100.0", -1)]
    public void Compares(string left, string right, int expected)
    {
        Assert.Equal(expected, Math.Sign(GameVersion.Compare(left, right)!.Value));
    }

    [Fact]
    public void UnknownFormatIsNotComparable()
    {
        Assert.Null(GameVersion.Compare("beta", "v1"));
    }
}

public class LauncherStoreTests
{
    [Fact]
    public void CreatesDefaultProfileAndRoundTrips()
    {
        using var temp = new TempDir();
        var paths = new LauncherPaths(temp.Path);
        var store = new LauncherStore(paths);
        var state = store.Load();
        Assert.Single(state.Profiles);
        state.Profiles[0].EnabledMods.Add("ModA");
        store.Save(state);

        var reloaded = new LauncherStore(paths).Load();

        Assert.Equal(new[] { "ModA" }, reloaded.Profiles[0].EnabledMods);
        Assert.Equal(state.SelectedProfileId, reloaded.SelectedProfileId);
    }

    [Fact]
    public void SetsAsideBrokenStateInsteadOfOverwriting()
    {
        using var temp = new TempDir();
        var paths = new LauncherPaths(temp.Path);
        File.WriteAllText(paths.StateFile, "{ not json");
        var store = new LauncherStore(paths);

        store.Load();

        Assert.NotNull(store.SetAsideBrokenFile);
        Assert.Equal("{ not json", File.ReadAllText(store.SetAsideBrokenFile!));
    }
}
