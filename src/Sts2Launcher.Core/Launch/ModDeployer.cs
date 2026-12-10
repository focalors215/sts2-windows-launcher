using Sts2Launcher.Core.Games;
using Sts2Launcher.Core.IO;
using Sts2Launcher.Core.Mods;

namespace Sts2Launcher.Core.Launch;

/// <summary>
/// Copies a profile's MODs into one launcher-owned subfolder of the game's mods folder. MODs the user placed in the
/// mods folder by hand are never touched.
/// </summary>
public static class ModDeployer
{
    public const string ManagedDirName = "_sts2launcher";
    public const string MarkerFileName = ".sts2launcher-managed";

    public static string ModsDir(string gameDir) => GameLayout.Of(gameDir).ModsDir;
    public static string ManagedDir(string gameDir) => Path.Combine(ModsDir(gameDir), ManagedDirName);

    /// <summary>MODs in the game's mods folder that the launcher did not put there.</summary>
    public static IReadOnlyList<ModManifest> ListUnmanaged(string gameDir)
    {
        string mods = ModsDir(gameDir);
        if (!Directory.Exists(mods)) return [];
        string managed = ManagedDir(gameDir);
        return ModScanner.Scan(mods)
            .Where(m => !FileUtil.IsWithin(managed, m.Directory))
            .Select(m => m.Manifest)
            .ToList();
    }

    /// <summary>Replaces the launcher's subfolder with exactly the given MODs, prefixed so folder order follows load order.</summary>
    public static void Deploy(string gameDir, IReadOnlyList<InstalledMod> mods)
    {
        try
        {
            Rebuild(ManagedDir(gameDir), mods);
        }
        catch (UnauthorizedAccessException exception) when (GamePlatform.Current.IsMac)
        {
            // macOS 13 and later stop one app from changing another app's bundle until the user allows it.
            throw new InvalidOperationException(
                "macOS 不允许启动器往游戏里放 MOD。请打开“系统设置 → 隐私与安全性 → App 管理”，打开本启动器的开关，然后重新启动启动器。\n\n"
                + exception.Message, exception);
        }
    }

    private static void Rebuild(string managed, IReadOnlyList<InstalledMod> mods)
    {
        if (Directory.Exists(managed))
        {
            if (!File.Exists(Path.Combine(managed, MarkerFileName)))
            {
                throw new InvalidOperationException($"{managed} 不是启动器创建的文件夹，为安全起见不会清空它。请改名或移走后再启动。");
            }
            FileUtil.DeleteDirectory(managed);
        }
        if (mods.Count == 0) return;

        Directory.CreateDirectory(managed);
        File.WriteAllText(Path.Combine(managed, MarkerFileName), "This folder is rebuilt by Sts2Launcher on every launch. Do not put files here.\n");
        for (int i = 0; i < mods.Count; i++)
        {
            string target = Path.Combine(managed, $"{i:D3}_{mods[i].Id}");
            FileUtil.CopyDirectory(mods[i].Directory, target);
        }
    }

    public static void Clear(string gameDir) => Deploy(gameDir, []);
}
