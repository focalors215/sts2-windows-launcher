namespace Sts2Launcher.Core.Steam.Cloud;

/// <summary>
/// Which save files take part in cloud sync and how cloud paths map to the local account folder.
/// Only the game's own saves are accepted, so a cloud entry can never write somewhere unexpected.
/// </summary>
public static class CloudPaths
{
    private const string AutoCloudPrefix = "%GameInstall%/";

    private static readonly string[] SlotFiles =
    [
        "progress.save", "prefs.save", "current_run.save", "current_run.save.backup", "current_run_mp.save", "current_run_mp.save.backup",
    ];

    /// <summary>The local relative path for a cloud path, or null when the file is not one we sync.</summary>
    public static string? ToLocal(string remotePath, bool includeSettings)
    {
        string path = Normalize(remotePath);
        if (path.StartsWith(AutoCloudPrefix, StringComparison.OrdinalIgnoreCase)) path = path[AutoCloudPrefix.Length..];
        return IsSupported(path, includeSettings) ? path : null;
    }

    public static bool IsSupported(string localPath, bool includeSettings)
    {
        string path = Normalize(localPath);
        if (path.Length == 0 || path.Contains(':')) return false;
        if (path.Split('/').Any(p => p is "" or "." or "..")) return false;

        string lower = path.ToLowerInvariant();
        if (lower is "profile.save" or "modded/profile.save") return true;
        if (lower == "settings.save") return includeSettings;
        return IsSlotFile(lower, "") || IsSlotFile(lower, "modded/");
    }

    /// <summary>Full local path inside <paramref name="accountRoot"/>; throws if it would escape it.</summary>
    public static string Resolve(string accountRoot, string localPath)
    {
        string root = Path.GetFullPath(accountRoot);
        string full = Path.GetFullPath(Path.Combine(root, Normalize(localPath).Replace('/', Path.DirectorySeparatorChar)));
        if (!IO.FileUtil.IsWithin(root, full) || full.Length == root.TrimEnd(Path.DirectorySeparatorChar).Length)
        {
            throw new ArgumentException("云存档路径不安全：" + localPath);
        }
        return full;
    }

    public static string Normalize(string? path)
    {
        string value = (path ?? "").Trim().Replace('\\', '/');
        while (value.Contains("//")) value = value.Replace("//", "/");
        return value.TrimStart('/');
    }

    private static bool IsSlotFile(string lower, string prefix)
    {
        for (int slot = 1; slot <= 3; slot++)
        {
            string saves = $"{prefix}profile{slot}/saves/";
            if (!lower.StartsWith(saves, StringComparison.Ordinal)) continue;
            string rest = lower[saves.Length..];
            if (SlotFiles.Contains(rest)) return true;
            if (rest.StartsWith("history/", StringComparison.Ordinal) && rest.EndsWith(".run", StringComparison.Ordinal)
                && rest.Length > "history/".Length + 4 && !rest["history/".Length..].Contains('/'))
            {
                return true;
            }
        }
        return false;
    }
}
