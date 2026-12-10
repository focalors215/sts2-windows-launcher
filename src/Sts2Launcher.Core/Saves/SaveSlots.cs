using Sts2Launcher.Core.IO;
using Sts2Launcher.Core.State;

namespace Sts2Launcher.Core.Saves;

/// <summary>
/// Per-profile save isolation. The game (started with --force-steam off) always reads and writes
/// <c>%APPDATA%\SlayTheSpire2\default\1</c>; that folder holds the saves, progress and settings.save of one "owner" at a time.
/// Every other owner's folder is parked in <c>%APPDATA%\SlayTheSpire2\sts2launcher-profiles\&lt;owner&gt;</c> (same volume, so
/// swapping is two renames). The owner is <see cref="Shared"/> for profiles that share saves, or the profile id.
/// Changing the save path or the player ID instead would break multiplayer saves: the game requires the local player ID
/// (and so the folder name) to match the IDs stored in them.
/// </summary>
public sealed class SaveSlots(string userDataDir)
{
    public const string Shared = "shared";
    public const string StoreDirName = "sts2launcher-profiles";
    private const string ActiveFileName = "active.txt";

    public string UserDataDir { get; } = Path.GetFullPath(userDataDir);
    public string ActiveFolder => Path.Combine(UserDataDir, "default", "1");
    public string StoreDir => Path.Combine(UserDataDir, StoreDirName);
    private string ActiveFile => Path.Combine(StoreDir, ActiveFileName);

    public static string OwnerOf(LaunchProfile profile) => profile.IsolatedSaves ? profile.Id : Shared;

    /// <summary>Whose saves are in the game's folder right now. Without any record it is the shared one.</summary>
    public string ActiveOwner()
    {
        try
        {
            string owner = File.Exists(ActiveFile) ? File.ReadAllText(ActiveFile).Trim() : "";
            return IsValidOwner(owner) ? owner : Shared;
        }
        catch (IOException)
        {
            return Shared;
        }
    }

    /// <summary>Where the given owner's saves are now: the game's folder if active, otherwise its parked folder.</summary>
    public string FolderFor(string owner)
    {
        RequireValid(owner);
        return owner.Equals(ActiveOwner(), StringComparison.Ordinal) ? ActiveFolder : Path.Combine(StoreDir, owner);
    }

    public string FolderFor(LaunchProfile profile) => FolderFor(OwnerOf(profile));

    /// <summary>
    /// Puts the owner's saves into the game's folder, parking the current ones. The game must not be running.
    /// A profile's first isolated launch starts with no saves, but with a copy of the current settings.save so language,
    /// graphics and the MOD consent carry over. Returns a line for the launch log, or null when nothing changed.
    /// </summary>
    public string? Activate(string owner)
    {
        RequireValid(owner);
        string current = ActiveOwner();
        if (owner == current) return null;

        Directory.CreateDirectory(StoreDir);
        string parkCurrent = Path.Combine(StoreDir, current);
        string incoming = Path.Combine(StoreDir, owner);
        string? settingsSeed = null;

        if (Directory.Exists(ActiveFolder))
        {
            if (Directory.Exists(parkCurrent))
            {
                if (Directory.EnumerateFileSystemEntries(parkCurrent).Any())
                {
                    throw new InvalidOperationException(
                        $"无法切换存档：{parkCurrent} 已经存在且不是空的。为避免覆盖存档，请先检查这个文件夹，把它改名或移走。");
                }
                Directory.Delete(parkCurrent);
            }
            Directory.Move(ActiveFolder, parkCurrent);
            settingsSeed = Path.Combine(parkCurrent, GameConstants.SettingsFileName);
        }

        bool fresh = !Directory.Exists(incoming);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ActiveFolder)!);
            if (fresh)
            {
                Directory.CreateDirectory(ActiveFolder);
                if (settingsSeed != null && File.Exists(settingsSeed))
                {
                    File.Copy(settingsSeed, Path.Combine(ActiveFolder, GameConstants.SettingsFileName));
                }
            }
            else
            {
                Directory.Move(incoming, ActiveFolder);
            }
        }
        catch
        {
            // Put the previous saves back so the game still finds them.
            if (!Directory.Exists(ActiveFolder) && Directory.Exists(parkCurrent)) Directory.Move(parkCurrent, ActiveFolder);
            throw;
        }
        FileUtil.WriteAllTextAtomic(ActiveFile, owner);

        return fresh
            ? "这个配置第一次使用独立存档：已为它新建存档（沿用了当前的游戏设置）。"
            : owner == Shared ? "已切换回共用存档。" : "已切换到这个配置的独立存档。";
    }

    /// <summary>Profile ids are generated hex strings; anything else (paths, dots) is refused.</summary>
    private static bool IsValidOwner(string owner) =>
        owner.Length is > 0 and <= 64 && owner.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static void RequireValid(string owner)
    {
        if (!IsValidOwner(owner)) throw new ArgumentException("无效的存档名称：" + owner, nameof(owner));
    }
}

/// <summary>One set of saves: its owner (see <see cref="SaveSlots"/>), current folder, a label for the UI and its snapshot folder.</summary>
public sealed record SaveTarget(string Owner, string Folder, string Label, string SnapshotDir)
{
    public bool IsShared => Owner == SaveSlots.Shared;

    /// <summary>Suffix for per-save sync state, so each set of saves keeps its own baseline.</summary>
    public string StateSuffix => IsShared ? "" : "-profile-" + Owner;

    /// <summary>Isolated saves sync to their own WebDAV folder so they never mix with the shared ones.</summary>
    public string RemoteSlotSuffix => IsShared ? "" : "-" + Owner;

    public SaveSnapshots Snapshots(Func<bool>? gameRunning = null) => new(Folder, SnapshotDir, gameRunning);
}
