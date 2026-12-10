using System.Globalization;
using Sts2Launcher.Core.IO;
using Sts2Launcher.Core.State;

namespace Sts2Launcher.Core.Games;

public sealed class GameImportException(string message) : Exception(message);

/// <summary>Adds game copies: the Steam install, an existing folder, or a PC zip extracted into the launcher's data folder.</summary>
public sealed class GameImporter
{
    private readonly LauncherPaths _paths;

    public GameImporter(LauncherPaths paths)
    {
        _paths = paths;
    }

    public GameRecord FromSteam(SteamGameLocation location)
    {
        var inspection = RequireValid(location.InstallDirectory);
        return NewRecord(inspection, GameSource.Steam, $"Steam 版 {inspection.DisplayVersion}", location.BetaBranch ?? inspection.Branch);
    }

    public GameRecord FromFolder(string directory, string? name = null)
    {
        var inspection = RequireValid(Path.GetFullPath(directory));
        if (FileUtil.IsWithin(_paths.DataRoot, inspection.Directory))
        {
            throw new GameImportException("这个文件夹在启动器自己的数据目录里，不能再作为外部文件夹添加。");
        }
        return NewRecord(inspection, GameSource.Folder, name ?? $"本地 {inspection.DisplayVersion}", inspection.Branch);
    }

    /// <summary>Registers a copy the Steam downloader finished writing inside the games folder.</summary>
    public GameRecord FromDownload(string directory, string branch, string? name = null)
    {
        string full = Path.GetFullPath(directory);
        if (!FileUtil.IsWithin(_paths.GamesDir, full)) throw new GameImportException("下载目录不在启动器的游戏文件夹里。");
        var inspection = RequireValid(full);
        File.WriteAllText(Path.Combine(full, "steam_appid.txt"), GameConstants.SteamAppId.ToString(CultureInfo.InvariantCulture));
        return NewRecord(inspection, GameSource.Downloaded, name ?? $"下载 {inspection.DisplayVersion}", branch);
    }

    /// <summary>Extracts a PC game zip into the launcher's games folder. The original zip is not modified.</summary>
    public GameRecord ImportZip(string zipPath, string? name = null, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(zipPath)) throw new GameImportException("找不到压缩包。");
        string staging = _paths.NewStagingDirectory();
        try
        {
            SafeZip.Extract(zipPath, staging, SafeZip.Limits.Game, progress, cancellationToken);
            string root = GameInspector.FindGameRoot(staging)
                ?? throw new GameImportException($"压缩包里没有找到 {GameConstants.ExeName}，这不像是电脑版游戏。");
            var inspection = GameInspector.Inspect(root);
            if (!inspection.IsValid) throw new GameImportException(string.Join("\n", inspection.Problems));

            string id = LauncherStore.NewId();
            string destination = Path.Combine(_paths.GamesDir, id);
            Directory.CreateDirectory(_paths.GamesDir);
            Directory.Move(root, destination);
            // Lets Steamworks initialise for a copy outside Steam's library instead of relaunching the Steam copy.
            File.WriteAllText(Path.Combine(destination, "steam_appid.txt"), GameConstants.SteamAppId.ToString(CultureInfo.InvariantCulture));

            var record = NewRecord(inspection with { Directory = destination }, GameSource.Imported,
                name ?? $"导入 {inspection.DisplayVersion}", inspection.Branch);
            record.Id = id;
            return record;
        }
        catch (InvalidDataException exception)
        {
            throw new GameImportException(exception.Message);
        }
        finally
        {
            FileUtil.DeleteDirectory(staging);
        }
    }

    /// <summary>Deletes files only for imported copies the launcher owns; other sources are just forgotten.</summary>
    public void DeleteFilesIfOwned(GameRecord record)
    {
        if (record.Source is not (GameSource.Imported or GameSource.Downloaded)) return;
        if (!FileUtil.IsWithin(_paths.GamesDir, record.Directory) || Path.GetFullPath(record.Directory) == Path.GetFullPath(_paths.GamesDir))
        {
            throw new InvalidOperationException("导入的游戏不在启动器数据目录里，拒绝删除。");
        }
        FileUtil.DeleteDirectory(record.Directory);
    }

    private static GameInspection RequireValid(string directory)
    {
        var inspection = GameInspector.Inspect(directory);
        if (!inspection.IsValid) throw new GameImportException(string.Join("\n", inspection.Problems));
        return inspection;
    }

    private static GameRecord NewRecord(GameInspection inspection, GameSource source, string name, string? branch) => new()
    {
        Id = LauncherStore.NewId(),
        Name = name,
        Directory = inspection.Directory,
        Source = source,
        Version = inspection.Version,
        Branch = branch,
        MainAssemblySha256 = inspection.MainAssemblySha256,
    };
}
