using System.Diagnostics;
using System.Globalization;
using Sts2Launcher.Core.Mods;
using Sts2Launcher.Core.State;

namespace Sts2Launcher.Core.Launch;

public sealed class LaunchBlockedException(IReadOnlyList<string> reasons)
    : Exception(string.Join("\n", reasons))
{
    public IReadOnlyList<string> Reasons { get; } = reasons;
}

public sealed record LaunchReport(IReadOnlyList<string> Log, IReadOnlyList<ProfileIssue> Warnings);

/// <summary>Hooks for the parts of launching that touch the real system, so tests can replace them.</summary>
public interface ILaunchEnvironment
{
    bool IsGameRunning();
    IReadOnlyList<string> FindSettingsFiles();
    void Start(ProcessStartInfo startInfo);
}

public sealed class SystemLaunchEnvironment : ILaunchEnvironment
{
    public bool IsGameRunning()
    {
        var processes = Process.GetProcessesByName(GameConstants.ProcessName);
        foreach (var p in processes) p.Dispose();
        return processes.Length > 0;
    }

    public IReadOnlyList<string> FindSettingsFiles() => GameSettingsFile.Find();

    public void Start(ProcessStartInfo startInfo)
    {
        using var _ = Process.Start(startInfo);
    }
}

public sealed class GameLauncher
{
    private readonly ModLibrary _library;
    private readonly ILaunchEnvironment _environment;

    public GameLauncher(ModLibrary library, ILaunchEnvironment? environment = null)
    {
        _library = library;
        _environment = environment ?? new SystemLaunchEnvironment();
    }

    public LaunchReport Launch(LaunchProfile profile, GameRecord? game)
    {
        if (_environment.IsGameRunning())
        {
            throw new LaunchBlockedException(["游戏已经在运行，请先关闭再启动。"]);
        }
        var installed = _library.List();
        var unmanaged = game == null ? [] : ModDeployer.ListUnmanaged(game.Directory);
        var issues = ProfileValidator.Validate(profile, game, installed, unmanaged);
        var errors = issues.Where(i => i.Level == IssueLevel.Error).Select(i => i.Message).ToList();
        if (errors.Count > 0 || game == null) throw new LaunchBlockedException(errors);

        var log = new List<string>();
        var byId = installed.ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);
        var mods = profile.EnabledMods.Select(id => byId[id]).ToList();

        ModDeployer.Deploy(game.Directory, mods);
        log.Add(mods.Count == 0 ? "这个配置没有启用 MOD，已清空启动器放进游戏的 MOD。" : $"已放入 {mods.Count} 个 MOD。");

        var ids = mods.Select(m => m.Id).ToList();
        var settingsFiles = _environment.FindSettingsFiles();
        if (settingsFiles.Count == 0 && ids.Count > 0)
        {
            log.Add("还没有找到游戏设置文件（游戏从未运行过）。首次进入游戏时如果提示检测到 MOD，请选择启用。");
        }
        foreach (string file in settingsFiles)
        {
            log.Add(GameSettingsFile.Apply(file, ids)
                ? $"已更新 MOD 设置：{file}"
                : $"无法读取 {file}，没有修改它。");
        }

        var startInfo = BuildStartInfo(profile, game);
        _environment.Start(startInfo);
        log.Add($"已启动：{startInfo.FileName} {startInfo.Arguments}".TrimEnd());
        return new LaunchReport(log, issues.Where(i => i.Level == IssueLevel.Warning).ToList());
    }

    public static ProcessStartInfo BuildStartInfo(LaunchProfile profile, GameRecord game)
    {
        string arguments = profile.LaunchArguments?.Trim() ?? "";
        if (game.Source == GameSource.Steam && profile.LaunchThroughSteam)
        {
            string url = $"steam://run/{GameConstants.SteamAppId.ToString(CultureInfo.InvariantCulture)}";
            if (arguments.Length > 0) url += "//" + Uri.EscapeDataString(arguments) + "/";
            return new ProcessStartInfo(url) { UseShellExecute = true };
        }
        return new ProcessStartInfo(Path.Combine(game.Directory, GameConstants.ExeName), arguments)
        {
            WorkingDirectory = game.Directory,
            UseShellExecute = false,
        };
    }
}
