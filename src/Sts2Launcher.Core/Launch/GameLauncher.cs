using System.Diagnostics;
using Sts2Launcher.Core.Games;
using Sts2Launcher.Core.Mods;
using Sts2Launcher.Core.Saves;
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

    /// <summary>The game's user folder, %APPDATA%\SlayTheSpire2.</summary>
    string UserDataDir { get; }

    IReadOnlyList<string> FindSettingsFiles();
    void Start(ProcessStartInfo startInfo);
}

public sealed class SystemLaunchEnvironment : ILaunchEnvironment
{
    public bool IsGameRunning() => GameProcess.IsRunning();

    public string UserDataDir => GameSettingsFile.DefaultUserDataDir();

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
        try
        {
            string? switched = new SaveSlots(_environment.UserDataDir).Activate(SaveSlots.OwnerOf(profile));
            if (switched != null) log.Add(switched);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new LaunchBlockedException(["切换存档失败：" + ex.Message]);
        }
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

        GameLayout.Of(game.Directory).EnsureExecutable();
        var startInfo = BuildStartInfo(profile, game);
        _environment.Start(startInfo);
        log.Add("已启动：" + CommandLine(profile, game));
        return new LaunchReport(log, issues.Where(i => i.Level == IssueLevel.Warning).ToList());
    }

    /// <summary>
    /// Always starts the program directly with <c>--force-steam off</c>, so the game runs without the Steam client or a Steam
    /// login. On macOS that is the executable inside the .app bundle, not "open", so the arguments reach the game.
    /// </summary>
    public static ProcessStartInfo BuildStartInfo(LaunchProfile profile, GameRecord game)
    {
        var layout = GameLayout.Of(game.Directory);
        return new ProcessStartInfo(layout.Executable, BuildArguments(profile))
        {
            WorkingDirectory = layout.IsMacApp ? Path.GetDirectoryName(layout.Executable)! : game.Directory,
            UseShellExecute = false,
        };
    }

    /// <summary>The full command line, as shown in the launch preview.</summary>
    public static string CommandLine(LaunchProfile profile, GameRecord game)
    {
        string arguments = BuildArguments(profile);
        return $"\"{GameLayout.Of(game.Directory).Executable}\"" + (arguments.Length > 0 ? " " + arguments : "");
    }

    /// <summary>
    /// The rendering driver (unless the user's own arguments pick one), then <c>--force-steam off</c>, then the user's arguments.
    /// Any <c>--force-steam</c> the user typed is dropped: launching through Steam is not supported.
    /// </summary>
    public static string BuildArguments(LaunchProfile profile)
    {
        var user = SplitArguments(profile.LaunchArguments ?? "");
        user = RemoveOption(user, ForceSteamOption);
        var parts = new List<string>();
        string driver = (profile.RenderingDriver ?? "").Trim();
        if (driver.Length > 0 && !user.Any(a => a.Equals(RenderingDriverOption, StringComparison.OrdinalIgnoreCase)))
        {
            parts.Add(RenderingDriverOption);
            parts.Add(driver);
        }
        parts.Add(ForceSteamOption);
        parts.Add("off");
        parts.AddRange(user);
        return string.Join(" ", parts.Select(Quote));
    }

    public const string ForceSteamOption = "--force-steam";
    public const string RenderingDriverOption = "--rendering-driver";

    /// <summary>Splits like the Windows command line: spaces separate, double quotes group.</summary>
    internal static List<string> SplitArguments(string text)
    {
        var result = new List<string>();
        var current = new System.Text.StringBuilder();
        bool quoted = false, any = false;
        foreach (char c in text)
        {
            if (c == '"') { quoted = !quoted; any = true; continue; }
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (any) result.Add(current.ToString());
                current.Clear();
                any = false;
                continue;
            }
            current.Append(c);
            any = true;
        }
        if (any) result.Add(current.ToString());
        return result;
    }

    /// <summary>Removes "--name value" and "--name=value".</summary>
    private static List<string> RemoveOption(List<string> args, string name)
    {
        var result = new List<string>();
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Count && !args[i + 1].StartsWith('-')) i++;
                continue;
            }
            if (args[i].StartsWith(name + "=", StringComparison.OrdinalIgnoreCase)) continue;
            result.Add(args[i]);
        }
        return result;
    }

    private static string Quote(string arg) =>
        arg.Length > 0 && !arg.Any(c => char.IsWhiteSpace(c) || c == '"') ? arg : "\"" + arg.Replace("\"", "\\\"") + "\"";
}
