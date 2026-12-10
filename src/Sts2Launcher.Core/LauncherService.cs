using Sts2Launcher.Core.Games;
using Sts2Launcher.Core.Launch;
using Sts2Launcher.Core.Mods;
using Sts2Launcher.Core.Saves;
using Sts2Launcher.Core.State;

namespace Sts2Launcher.Core;

/// <summary>Everything the UI does goes through here, so state changes are saved in one place.</summary>
public sealed class LauncherService
{
    private readonly LauncherStore _store;
    private readonly object _gate = new();

    public LauncherService(LauncherPaths paths, SteamLibraryLocator? steam = null, ILaunchEnvironment? environment = null)
    {
        Paths = paths;
        _store = new LauncherStore(paths);
        State = _store.Load();
        Steam = steam ?? new SteamLibraryLocator();
        Games = new GameImporter(paths);
        Mods = new ModLibrary(paths);
        ModSources = new ModSourceStore(Path.Combine(paths.DataRoot, "mod-sources.json"));
        _environment = environment ?? new SystemLaunchEnvironment();
        Launcher = new GameLauncher(Mods, _environment);
        CleanStaging();
        BuiltinModsInstalled = BuiltinMods.EnsureInstalled(this);
    }

    public LauncherPaths Paths { get; }
    public LauncherState State { get; }
    public SteamLibraryLocator Steam { get; }
    public GameImporter Games { get; }
    public ModLibrary Mods { get; }
    public ModSourceStore ModSources { get; }
    public GameLauncher Launcher { get; }

    /// <summary>Built-in MODs installed or updated at startup, for the log.</summary>
    public IReadOnlyList<string> BuiltinModsInstalled { get; }
    public string? SetAsideBrokenStateFile => _store.SetAsideBrokenFile;

    public LaunchProfile SelectedProfile => State.FindProfile(State.SelectedProfileId) ?? State.Profiles[0];

    public void Save()
    {
        lock (_gate) _store.Save(State);
    }

    /// <summary>Adds Steam copies that are not registered yet. Returns how many were added.</summary>
    public int AddSteamGames()
    {
        int added = 0;
        foreach (var location in Steam.FindGame())
        {
            if (State.Games.Any(g => SamePath(g.Directory, location.InstallDirectory))) continue;
            try
            {
                AddGame(Games.FromSteam(location));
                added++;
            }
            catch (GameImportException)
            {
                // An incomplete Steam download is not an error worth interrupting the user for.
            }
        }
        return added;
    }

    public GameRecord AddGame(GameRecord record)
    {
        var existing = State.Games.FirstOrDefault(g => SamePath(g.Directory, record.Directory));
        if (existing != null) return existing;
        State.Games.Add(record);
        foreach (var profile in State.Profiles.Where(p => State.FindGame(p.GameId) == null))
        {
            profile.GameId = record.Id;
        }
        Save();
        return record;
    }

    public void RemoveGame(GameRecord record, bool deleteFiles)
    {
        if (deleteFiles) Games.DeleteFilesIfOwned(record);
        State.Games.Remove(record);
        foreach (var profile in State.Profiles.Where(p => p.GameId == record.Id))
        {
            profile.GameId = State.Games.FirstOrDefault()?.Id;
        }
        Save();
    }

    public void RefreshGame(GameRecord record)
    {
        var inspection = GameInspector.Inspect(record.Directory);
        record.Version = inspection.Version ?? record.Version;
        record.MainAssemblySha256 = inspection.MainAssemblySha256 ?? record.MainAssemblySha256;
        Save();
    }

    public LaunchProfile CreateProfile(string name, LaunchProfile? copyFrom = null)
    {
        var profile = new LaunchProfile
        {
            Id = LauncherStore.NewId(),
            Name = name,
            GameId = copyFrom?.GameId ?? State.Games.FirstOrDefault()?.Id,
            EnabledMods = copyFrom?.EnabledMods.ToList() ?? [],
            LaunchArguments = copyFrom?.LaunchArguments ?? "",
            RenderingDriver = copyFrom?.RenderingDriver ?? GamePlatform.Current.DefaultRenderingDriver,
            // A copy keeps the choice but starts its own isolated saves empty; it never shares another profile's.
            IsolatedSaves = copyFrom?.IsolatedSaves ?? false,
        };
        State.Profiles.Add(profile);
        State.SelectedProfileId = profile.Id;
        Save();
        return profile;
    }

    public void DeleteProfile(LaunchProfile profile)
    {
        if (State.Profiles.Count <= 1) throw new InvalidOperationException("至少要保留一个启动配置。");
        State.Profiles.Remove(profile);
        if (State.SelectedProfileId == profile.Id) State.SelectedProfileId = State.Profiles[0].Id;
        Save();
    }

    public void SetModEnabled(LaunchProfile profile, string modId, bool enabled)
    {
        profile.EnabledMods.RemoveAll(id => id.Equals(modId, StringComparison.OrdinalIgnoreCase));
        if (enabled) profile.EnabledMods.Add(modId);
        Save();
    }

    public void MoveMod(LaunchProfile profile, string modId, int delta)
    {
        int index = profile.EnabledMods.FindIndex(id => id.Equals(modId, StringComparison.OrdinalIgnoreCase));
        int target = index + delta;
        if (index < 0 || target < 0 || target >= profile.EnabledMods.Count) return;
        (profile.EnabledMods[index], profile.EnabledMods[target]) = (profile.EnabledMods[target], profile.EnabledMods[index]);
        Save();
    }

    /// <summary>Removes a MOD from the library and from every profile that used it.</summary>
    public void DeleteMod(string modId)
    {
        Mods.Remove(modId);
        ModSources.Remove(modId);
        foreach (var profile in State.Profiles)
        {
            profile.EnabledMods.RemoveAll(id => id.Equals(modId, StringComparison.OrdinalIgnoreCase));
        }
        Save();
    }

    public IReadOnlyList<ProfileIssue> Validate(LaunchProfile profile)
    {
        var game = State.FindGame(profile.GameId);
        var unmanaged = game == null || !Directory.Exists(game.Directory) ? [] : ModDeployer.ListUnmanaged(game.Directory);
        return ProfileValidator.Validate(profile, game, Mods.List(), unmanaged);
    }

    private readonly ILaunchEnvironment _environment;

    public SaveSlots SaveSlots => new(_environment.UserDataDir);

    /// <summary>The saves the given profile uses, wherever they are right now.</summary>
    public SaveTarget SavesOf(LaunchProfile profile)
    {
        string owner = SaveSlots.OwnerOf(profile);
        string label = profile.IsolatedSaves ? $"“{profile.Name}”的独立存档" : "共用存档";
        string snapshots = owner == SaveSlots.Shared
            ? Path.Combine(Paths.DataRoot, "snapshots")
            : Path.Combine(Paths.DataRoot, "snapshots", "profiles", owner);
        return new SaveTarget(owner, SaveSlots.FolderFor(owner), label, snapshots);
    }

    public SaveTarget SelectedSaves() => SavesOf(SelectedProfile);

    /// <summary>Automatic fixes for the profile's MOD list (see <see cref="ProfileValidator.AutoFix"/>).</summary>
    public IReadOnlyList<string> AutoFixProfile(LaunchProfile profile)
    {
        var changes = ProfileValidator.AutoFix(profile, Mods.List());
        if (changes.Count > 0) Save();
        return changes;
    }

    private Steam.AnonymousWorkshop? _anonymousWorkshop;

    /// <summary>Workshop details and Supply Station downloads that need no Steam login.</summary>
    public Steam.AnonymousWorkshop AnonymousWorkshop => _anonymousWorkshop ??= new Steam.AnonymousWorkshop(Paths, Mods, ModSources);

    /// <summary>Numbers for the home page. Reads the disk; call off the UI thread when the save folder may be large.</summary>
    public DashboardStats Stats(LaunchProfile profile)
    {
        var game = State.FindGame(profile.GameId);
        var library = Mods.List();
        var saves = SavesOf(profile);
        var snapshots = saves.Snapshots();
        var (normal, modded) = snapshots.ProfileCounts();
        long bytes = 0;
        int files = 0;
        if (Directory.Exists(saves.Folder))
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var file in new DirectoryInfo(saves.Folder).EnumerateFiles("*", options))
            {
                bytes += file.Length;
                files++;
            }
        }
        var snapshotList = snapshots.List();
        return new DashboardStats(
            State.Games.Count, game?.Name, game?.Version,
            profile.EnabledMods.Count(id => library.Any(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase))), library.Count,
            normal, modded, files, bytes, snapshotList.Count, snapshotList.FirstOrDefault()?.CreatedAt,
            saves.Label, Validate(profile).Count(i => i.Level == IssueLevel.Error));
    }

    public Lan.LanSettingsFile LanSettings() => Lan.LanSettingsFile.Load(_environment.UserDataDir);

    public const string ToolsModId = "sts2launcher_tools";
    public const string UnlockAllFlag = "sts2launcher_unlock_all.flag";

    /// <summary>
    /// Asks the tools MOD to unlock everything the next time this profile's saves load: snapshots the saves first,
    /// leaves a flag file in them and enables the tools MOD for the profile. Returns lines for the log.
    /// </summary>
    public IReadOnlyList<string> RequestUnlockAll(LaunchProfile profile)
    {
        if (Mods.Find(ToolsModId) == null)
        {
            throw new InvalidOperationException("MOD 库里没有“启动器工具”MOD（启动器自带）。重新打开启动器会自动放回；如果是你删掉的，请先恢复它。");
        }
        var saves = SavesOf(profile);
        var log = new List<string>();
        var snapshot = saves.Snapshots(() => _environment.IsGameRunning()).Create("before-unlock-all");
        if (snapshot != null) log.Add($"已先拍存档快照：{snapshot.CreatedText}，需要时可以在“存档”页恢复。");
        Directory.CreateDirectory(saves.Folder);
        File.WriteAllText(Path.Combine(saves.Folder, UnlockAllFlag), "Requested by Sts2Launcher. Removed by the sts2launcher_tools MOD once applied.\n");
        if (!profile.EnabledMods.Contains(ToolsModId, StringComparer.OrdinalIgnoreCase))
        {
            SetModEnabled(profile, ToolsModId, true);
            log.Add($"已在“{profile.Name}”里启用“启动器工具”MOD。");
        }
        log.Add($"下次用“{profile.Name}”启动游戏、进入主菜单时会全部解锁（{saves.Label}）。");
        return log;
    }

    public LaunchReport Launch(LaunchProfile profile) => Launcher.Launch(profile, State.FindGame(profile.GameId));

    private void CleanStaging()
    {
        try
        {
            if (Directory.Exists(Paths.StagingDir)) IO.FileUtil.DeleteDirectory(Paths.StagingDir);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
