using Sts2Launcher.Core.Saves;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Sts2Launcher.Core.Launch;
using Sts2Launcher.Core.Mods;
using Sts2Launcher.Core.State;

namespace Sts2Launcher.Core.Tests;

public class ProfileValidatorTests
{
    private static InstalledMod Mod(TempDir temp, string id, object[]? deps = null, string version = "1.0", string? minGame = null) =>
        new(ModManifest.TryParse(File.ReadAllText(Path.Combine(TestFiles.Mod(temp.Sub("lib", id), id, version, deps, minGame), id + ".json")))!,
            Path.Combine(temp.Path, "lib", id));

    [Fact]
    public void FlagsMissingAndDisabledDependencies()
    {
        using var temp = new TempDir();
        var game = new GameRecord { Name = "g", Directory = TestFiles.Game(temp.Sub("game")), Version = "v0.113.1" };
        var library = new[] { Mod(temp, "A", ["Base", "Missing"]), Mod(temp, "Base") };
        var profile = new LaunchProfile { EnabledMods = ["A"] };

        var issues = ProfileValidator.Validate(profile, game, library);

        Assert.Equal(2, issues.Count(i => i.Level == IssueLevel.Error));
        Assert.Contains(issues, i => i.Message.Contains("Missing"));
        Assert.Contains(issues, i => i.Message.Contains("没有启用"));
    }

    [Fact]
    public void WarnsAboutOrderAndVersionsWithoutBlocking()
    {
        using var temp = new TempDir();
        var game = new GameRecord { Name = "g", Directory = TestFiles.Game(temp.Sub("game")), Version = "v0.111.1" };
        var library = new[]
        {
            Mod(temp, "A", [new { id = "Base", min_version = "2.0" }], minGame: "v0.113.0"),
            Mod(temp, "Base", version: "1.5"),
        };
        var profile = new LaunchProfile { EnabledMods = ["A", "Base"] };

        var issues = ProfileValidator.Validate(profile, game, library);

        Assert.DoesNotContain(issues, i => i.Level == IssueLevel.Error);
        Assert.Equal(3, issues.Count);
    }

    [Fact]
    public void BlocksWithoutGameOrWhenManualCopyConflicts()
    {
        using var temp = new TempDir();
        var library = new[] { Mod(temp, "A") };
        var profile = new LaunchProfile { EnabledMods = ["A"] };
        Assert.Contains(ProfileValidator.Validate(profile, null, library), i => i.Level == IssueLevel.Error);

        var game = new GameRecord { Name = "g", Directory = TestFiles.Game(temp.Sub("game")) };
        var conflict = ProfileValidator.Validate(profile, game, library, [library[0].Manifest]);
        Assert.Contains(conflict, i => i.Message.Contains("冲突"));
    }
}

public class ModDeployerTests
{
    [Fact]
    public void DeploysInOrderReplacesPreviousAndLeavesManualModsAlone()
    {
        using var temp = new TempDir();
        string game = TestFiles.Game(temp.Sub("game"));
        TestFiles.Mod(Path.Combine(game, "mods", "Manual"), "Manual");
        var a = new InstalledMod(ModManifest.TryParse("{\"id\":\"A\",\"has_dll\":true}")!, TestFiles.Mod(temp.Sub("lib", "A"), "A"));
        var b = new InstalledMod(ModManifest.TryParse("{\"id\":\"B\",\"has_dll\":true}")!, TestFiles.Mod(temp.Sub("lib", "B"), "B"));

        ModDeployer.Deploy(game, [b, a]);
        string managed = ModDeployer.ManagedDir(game);
        Assert.True(File.Exists(Path.Combine(managed, "000_B", "B.dll")));
        Assert.True(File.Exists(Path.Combine(managed, "001_A", "A.dll")));

        ModDeployer.Deploy(game, [a]);
        Assert.False(Directory.Exists(Path.Combine(managed, "000_B")));
        Assert.True(File.Exists(Path.Combine(game, "mods", "Manual", "Manual.dll")));
        Assert.Equal("Manual", Assert.Single(ModDeployer.ListUnmanaged(game)).Id);

        ModDeployer.Clear(game);
        Assert.False(Directory.Exists(managed));
    }

    [Fact]
    public void RefusesToClearFolderItDidNotCreate()
    {
        using var temp = new TempDir();
        string game = TestFiles.Game(temp.Sub("game"));
        string foreign = Path.Combine(game, "mods", ModDeployer.ManagedDirName);
        Directory.CreateDirectory(foreign);
        File.WriteAllText(Path.Combine(foreign, "keep.txt"), "user file");

        Assert.Throws<InvalidOperationException>(() => ModDeployer.Deploy(game, []));
        Assert.True(File.Exists(Path.Combine(foreign, "keep.txt")));
    }
}

public class GameSettingsFileTests
{
    [Fact]
    public void EnablesProfileModsFirstAndKeepsEverythingElse()
    {
        using var temp = new TempDir();
        string file = Path.Combine(temp.Path, "settings.save");
        File.WriteAllText(file, """
            { "fps_limit": 60,
              "mod_settings": { "mods_enabled": false, "mod_list": [
                { "id": "Other", "source": "mods_directory", "is_enabled": true },
                { "id": "B", "source": "mods_directory", "is_enabled": false, "extra": 1 },
                { "id": "B", "source": "steam_workshop", "is_enabled": false } ] } }
            """);

        Assert.True(GameSettingsFile.Apply(file, ["A", "B"]));

        var root = JsonNode.Parse(File.ReadAllText(file))!;
        Assert.Equal(60, (int)root["fps_limit"]!);
        Assert.True((bool)root["mod_settings"]!["mods_enabled"]!);
        var list = root["mod_settings"]!["mod_list"]!.AsArray();
        Assert.Equal(new[] { "A", "B", "Other", "B" }, list.Select(n => (string)n!["id"]!).ToArray());
        Assert.True((bool)list[1]!["is_enabled"]!);
        Assert.Equal(1, (int)list[1]!["extra"]!);
        Assert.Equal("steam_workshop", (string)list[3]!["source"]!);
        Assert.True(File.Exists(file + GameSettingsFile.BackupSuffix));
    }

    [Fact]
    public void LeavesUnreadableFileUntouched()
    {
        using var temp = new TempDir();
        string file = Path.Combine(temp.Path, "settings.save");
        File.WriteAllText(file, "binary?");

        Assert.False(GameSettingsFile.Apply(file, ["A"]));
        Assert.Equal("binary?", File.ReadAllText(file));
    }

    [Fact]
    public void FindsAccountSettingsButNotModdedCopies()
    {
        using var temp = new TempDir();
        File.WriteAllText(Path.Combine(temp.Sub("steam", "7656"), "settings.save"), "{}");
        File.WriteAllText(Path.Combine(temp.Sub("steam", "7656", "modded"), "settings.save"), "{}");

        var found = GameSettingsFile.Find(temp.Path);

        Assert.Single(found);
    }
}

public class GameLauncherTests
{
    internal sealed class FakeEnvironment : ILaunchEnvironment
    {
        public bool Running { get; set; }
        public List<string> SettingsFiles { get; } = [];
        public string UserDataDir { get; set; } = Path.Combine(Path.GetTempPath(), "sts2launcher-tests-unused");
        public ProcessStartInfo? Started { get; private set; }
        public bool IsGameRunning() => Running;
        public IReadOnlyList<string> FindSettingsFiles() => SettingsFiles;
        public void Start(ProcessStartInfo startInfo) => Started = startInfo;
    }

    [Fact]
    public void ImportedCopyDeploysModsUpdatesSettingsAndRunsExe()
    {
        using var temp = new TempDir();
        var paths = new LauncherPaths(temp.Sub("data"));
        var env = new FakeEnvironment();
        string settings = Path.Combine(temp.Path, "settings.save");
        File.WriteAllText(settings, "{}");
        env.SettingsFiles.Add(settings);
        var service = new LauncherService(paths, environment: env);
        service.Mods.Import(TestFiles.Mod(temp.Sub("src"), "ModA"), false);
        var game = service.AddGame(new GameRecord { Id = "g1", Name = "g", Source = GameSource.Imported, Directory = TestFiles.Game(temp.Sub("game")) });
        var profile = service.SelectedProfile;
        service.SetModEnabled(profile, "ModA", true);
        profile.LaunchArguments = "--fast";

        var report = service.Launch(profile);

        Assert.NotNull(env.Started);
        Assert.EndsWith(GameConstants.ExeName, env.Started!.FileName);
        Assert.Equal("--rendering-driver vulkan --force-steam off --fast", env.Started.Arguments);
        Assert.True(File.Exists(Path.Combine(ModDeployer.ManagedDir(game.Directory), "000_ModA", "ModA.dll")));
        Assert.Contains("ModA", File.ReadAllText(settings));
        Assert.NotEmpty(report.Log);
    }

    [Fact]
    public void IsolatedProfileSwapsItsSavesInOnLaunch()
    {
        using var temp = new TempDir();
        var env = new FakeEnvironment { UserDataDir = temp.Sub("appdata") };
        var service = new LauncherService(new LauncherPaths(temp.Sub("data")), environment: env);
        service.AddGame(new GameRecord { Id = "g1", Name = "g", Source = GameSource.Imported, Directory = TestFiles.Game(temp.Sub("game")) });
        var shared = service.SelectedProfile;
        string active = Path.Combine(env.UserDataDir, "default", "1");
        Directory.CreateDirectory(Path.Combine(active, "profile1", "saves"));
        File.WriteAllText(Path.Combine(active, "profile1", "saves", "progress.save"), "shared");
        File.WriteAllText(Path.Combine(active, "settings.save"), "{\"language\":\"zhs\"}");

        var isolated = service.CreateProfile("solo", shared);
        isolated.IsolatedSaves = true;
        Assert.Equal(Path.Combine(env.UserDataDir, "sts2launcher-profiles", isolated.Id), service.SavesOf(isolated).Folder);

        var report = service.Launch(isolated);
        Assert.Contains(report.Log, l => l.Contains("独立存档"));
        Assert.False(File.Exists(Path.Combine(active, "profile1", "saves", "progress.save")));
        Assert.Contains("zhs", File.ReadAllText(Path.Combine(active, "settings.save")));
        Assert.Equal(active, service.SavesOf(isolated).Folder);
        Assert.Equal("shared", File.ReadAllText(Path.Combine(service.SavesOf(shared).Folder, "profile1", "saves", "progress.save")));
        File.WriteAllText(Path.Combine(active, "solo.save"), "solo");

        service.Launch(shared);
        Assert.Equal("shared", File.ReadAllText(Path.Combine(active, "profile1", "saves", "progress.save")));
        service.Launch(isolated);
        Assert.Equal("solo", File.ReadAllText(Path.Combine(active, "solo.save")));
    }

    [Fact]
    public void UnlockAllLeavesFlagInTheProfilesSavesAndEnablesToolsMod()
    {
        using var temp = new TempDir();
        var env = new FakeEnvironment { UserDataDir = temp.Sub("appdata") };
        var service = new LauncherService(new LauncherPaths(temp.Sub("data")), environment: env);
        var profile = service.CreateProfile("solo");
        profile.IsolatedSaves = true;
        string folder = service.SavesOf(profile).Folder;
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "progress.save"), "{}");

        var log = service.RequestUnlockAll(profile);

        Assert.True(File.Exists(Path.Combine(folder, LauncherService.UnlockAllFlag)));
        Assert.Contains(LauncherService.ToolsModId, profile.EnabledMods);
        Assert.Single(service.SavesOf(profile).Snapshots(() => false).List());
        Assert.Contains(log, l => l.Contains("快照"));
        Assert.False(File.Exists(Path.Combine(env.UserDataDir, "default", "1", LauncherService.UnlockAllFlag)));
    }

    [Fact]
    public void SwitchRefusesToOverwriteAParkedFolder()
    {
        using var temp = new TempDir();
        var slots = new SaveSlots(temp.Path);
        Directory.CreateDirectory(slots.ActiveFolder);
        File.WriteAllText(Path.Combine(slots.ActiveFolder, "a.save"), "a");
        string parked = Path.Combine(slots.StoreDir, SaveSlots.Shared);
        Directory.CreateDirectory(parked);
        File.WriteAllText(Path.Combine(parked, "old.save"), "old");

        Assert.Throws<InvalidOperationException>(() => slots.Activate("abc123"));
        Assert.True(File.Exists(Path.Combine(slots.ActiveFolder, "a.save")));
        Assert.Equal(SaveSlots.Shared, slots.ActiveOwner());
        Assert.Throws<ArgumentException>(() => slots.Activate("../evil"));
    }

    [Fact]
    public void SteamCopyAlsoStartsDirectlyWithoutSteam()
    {
        var game = new GameRecord { Source = GameSource.Steam, Directory = Path.Combine("C:", "Games", "Slay the Spire 2") };
        var info = GameLauncher.BuildStartInfo(new LaunchProfile(), game);
        Assert.False(info.UseShellExecute);
        Assert.EndsWith(GameConstants.ExeName, info.FileName);
        Assert.Equal("--rendering-driver vulkan --force-steam off", info.Arguments);
        Assert.Equal($"\"{Path.Combine(game.Directory, GameConstants.ExeName)}\" --rendering-driver vulkan --force-steam off",
            GameLauncher.CommandLine(new LaunchProfile(), game));
    }

    [Theory]
    [InlineData("", "vulkan", "--rendering-driver vulkan --force-steam off")]
    [InlineData("", "", "--force-steam off")]
    [InlineData("--force-steam on --fast", "vulkan", "--rendering-driver vulkan --force-steam off --fast")]
    [InlineData("--force-steam=on", "d3d12", "--rendering-driver d3d12 --force-steam off")]
    [InlineData("--rendering-driver opengl3", "vulkan", "--force-steam off --rendering-driver opengl3")]
    [InlineData("--name \"two words\"", "", "--force-steam off --name \"two words\"")]
    public void AlwaysForcesSteamOff(string userArgs, string driver, string expected)
    {
        Assert.Equal(expected, GameLauncher.BuildArguments(new LaunchProfile { LaunchArguments = userArgs, RenderingDriver = driver }));
    }

    [Fact]
    public void BlocksWhileGameRunningOrProfileBroken()
    {
        using var temp = new TempDir();
        var env = new FakeEnvironment { Running = true };
        var service = new LauncherService(new LauncherPaths(temp.Sub("data")), environment: env);
        Assert.Throws<LaunchBlockedException>(() => service.Launch(service.SelectedProfile));

        env.Running = false;
        var blocked = Assert.Throws<LaunchBlockedException>(() => service.Launch(service.SelectedProfile));
        Assert.Contains(blocked.Reasons, r => r.Contains("选择游戏"));
        Assert.Null(env.Started);
    }
}
