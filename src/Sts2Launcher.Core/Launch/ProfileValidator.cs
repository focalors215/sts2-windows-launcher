using Sts2Launcher.Core.Games;
using Sts2Launcher.Core.Mods;
using Sts2Launcher.Core.State;

namespace Sts2Launcher.Core.Launch;

public enum IssueLevel { Warning, Error }

public sealed record ProfileIssue(IssueLevel Level, string Message, string? ModId = null)
{
    public override string ToString() => (Level == IssueLevel.Error ? "错误：" : "注意：") + Message;
}

/// <summary>Checks a launch profile before starting the game. Errors block the launch; warnings do not.</summary>
public static class ProfileValidator
{
    /// <summary>The launcher's LAN MOD. Its manifest says it does not affect gameplay, so the game leaves it out of the
    /// MOD list peers compare, and Android players (whose LAN support is built in) can join.</summary>
    public const string LanModId = "sts2launcher_lan";

    /// <summary>The launcher's 5-16 player MOD. It widens lobby fields on the wire, so everyone in the room needs it;
    /// Android and unmodded PCs cannot play with someone who has it on.</summary>
    public const string BigRoomModId = "sts2launcher_bigroom";

    /// <summary>
    /// Fixes what can be fixed automatically: drops enabled MODs that are no longer in the library, enables missing
    /// dependencies that are in the library (recursively), and orders every MOD after its dependencies (otherwise keeping
    /// the user's order). Returns a description of each change; empty when nothing changed.
    /// </summary>
    public static IReadOnlyList<string> AutoFix(LaunchProfile profile, IReadOnlyList<InstalledMod> library)
    {
        var changes = new List<string>();
        var byId = library.ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);

        var kept = new List<string>();
        foreach (string id in profile.EnabledMods)
        {
            if (!byId.TryGetValue(id, out var mod)) changes.Add($"移除了 MOD 库里已经没有的“{id}”。");
            else if (!kept.Contains(mod.Id, StringComparer.OrdinalIgnoreCase)) kept.Add(mod.Id);
        }

        var ordered = new List<string>();
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Place(string id, string? requiredBy)
        {
            if (ordered.Contains(id, StringComparer.OrdinalIgnoreCase) || !visiting.Add(id)) return; // placed, or a cycle
            var mod = byId[id];
            foreach (var dependency in mod.Manifest.Dependencies)
            {
                if (byId.ContainsKey(dependency.Id)) Place(byId[dependency.Id].Id, mod.Manifest.Name);
            }
            if (requiredBy != null && !kept.Contains(id, StringComparer.OrdinalIgnoreCase))
            {
                changes.Add($"启用了“{requiredBy}”需要的前置 MOD“{mod.Manifest.Name}”。");
            }
            ordered.Add(id);
        }
        foreach (string id in kept) Place(id, null);

        int moved = ordered.Where(id => kept.Contains(id, StringComparer.OrdinalIgnoreCase))
            .Zip(kept, (a, b) => !a.Equals(b, StringComparison.OrdinalIgnoreCase)).Count(x => x);
        if (moved > 0) changes.Add("调整了加载顺序，让前置 MOD 排在需要它的 MOD 前面。");

        if (!ordered.SequenceEqual(profile.EnabledMods, StringComparer.OrdinalIgnoreCase))
        {
            profile.EnabledMods.Clear();
            profile.EnabledMods.AddRange(ordered);
        }
        return changes;
    }

    public static IReadOnlyList<ProfileIssue> Validate(
        LaunchProfile profile,
        GameRecord? game,
        IReadOnlyList<InstalledMod> library,
        IReadOnlyList<ModManifest>? unmanagedGameMods = null)
    {
        var issues = new List<ProfileIssue>();
        if (game == null)
        {
            issues.Add(new(IssueLevel.Error, "这个配置还没有选择游戏。"));
        }
        else
        {
            var inspection = GameInspector.Inspect(game.Directory, computeHash: false);
            foreach (string problem in inspection.Problems)
            {
                issues.Add(new(IssueLevel.Error, $"游戏“{game.Name}”：{problem}"));
            }
        }

        var byId = library.ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);
        var enabled = new HashSet<string>(profile.EnabledMods, StringComparer.OrdinalIgnoreCase);
        var position = profile.EnabledMods.Select((id, index) => (id, index))
            .ToDictionary(x => x.id, x => x.index, StringComparer.OrdinalIgnoreCase);

        foreach (string id in profile.EnabledMods)
        {
            if (!byId.TryGetValue(id, out var mod))
            {
                issues.Add(new(IssueLevel.Error, $"已启用的 MOD“{id}”不在 MOD 库里（可能已被删除）。", id));
                continue;
            }
            var manifest = mod.Manifest;
            foreach (var dependency in manifest.Dependencies)
            {
                if (!byId.TryGetValue(dependency.Id, out var dependencyMod))
                {
                    if (unmanagedGameMods?.Any(m => m.Id.Equals(dependency.Id, StringComparison.OrdinalIgnoreCase)) == true) continue;
                    issues.Add(new(IssueLevel.Error, $"“{manifest.Name}”需要前置 MOD“{dependency.Id}”，但 MOD 库里没有。", id));
                }
                else if (!enabled.Contains(dependency.Id))
                {
                    issues.Add(new(IssueLevel.Error, $"“{manifest.Name}”需要前置 MOD“{dependencyMod.Manifest.Name}”，但它在这个配置里没有启用。", id));
                }
                else
                {
                    if (dependency.MinVersion != null && GameVersion.Compare(dependencyMod.Manifest.Version, dependency.MinVersion) < 0)
                    {
                        issues.Add(new(IssueLevel.Warning, $"“{manifest.Name}”需要“{dependencyMod.Manifest.Name}”{dependency.MinVersion} 以上，当前是 {dependencyMod.Manifest.Version}。", id));
                    }
                    if (position[dependency.Id] > position[id])
                    {
                        issues.Add(new(IssueLevel.Warning, $"前置 MOD“{dependencyMod.Manifest.Name}”排在“{manifest.Name}”后面，建议上移。", id));
                    }
                }
            }
            if (manifest.HasDll == true && !File.Exists(Path.Combine(mod.Directory, manifest.Id + ".dll")))
            {
                issues.Add(new(IssueLevel.Error, $"“{manifest.Name}”声明有 DLL，但找不到 {manifest.Id}.dll（游戏只认这个文件名）。请重新导入或下载这个 MOD。", id));
            }
            if (manifest.HasPck == true
                && !File.Exists(Path.Combine(mod.Directory, manifest.Id + ".pck"))
                && !(manifest.PckName is { Length: > 0 } pck && File.Exists(Path.Combine(mod.Directory, pck.EndsWith(".pck", StringComparison.OrdinalIgnoreCase) ? pck : pck + ".pck"))))
            {
                issues.Add(new(IssueLevel.Error, $"“{manifest.Name}”声明有 PCK 资源包，但找不到 {manifest.Id}.pck。请重新导入或下载这个 MOD。", id));
            }
            if (game?.Version != null && manifest.MinGameVersion != null && GameVersion.Compare(game.Version, manifest.MinGameVersion) < 0)
            {
                issues.Add(new(IssueLevel.Warning, $"“{manifest.Name}”要求游戏 {manifest.MinGameVersion} 以上，当前是 {game.Version}。", id));
            }
            if (unmanagedGameMods?.Any(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) == true)
            {
                issues.Add(new(IssueLevel.Error, $"游戏的 mods 文件夹里已经手动放了一份“{manifest.Name}”，会和启动器的副本冲突。请删掉其中一份。", id));
            }
        }
        AddMultiplayerWarnings(issues, enabled, profile.EnabledMods.Where(byId.ContainsKey).Select(id => byId[id].Manifest), unmanagedGameMods);
        return issues;
    }

    /// <summary>
    /// The game refuses peers whose gameplay-relevant MOD lists differ ("模组不匹配"). Android's LAN support is built into
    /// its launcher, so a PC that brings an extra gameplay MOD for multiplayer cannot play with a phone.
    /// </summary>
    private static void AddMultiplayerWarnings(List<ProfileIssue> issues, HashSet<string> enabled,
        IEnumerable<ModManifest> enabledMods, IReadOnlyList<ModManifest>? unmanagedGameMods)
    {
        if (enabled.Contains(BigRoomModId))
        {
            issues.Add(new(IssueLevel.Warning,
                "启用了“超过 4 人联机”：它改了联机数据格式，安卓手机和没启用它的电脑都没法和你联机（会提示“模组不匹配”）。和安卓一起玩时请在配置里取消勾选。",
                BigRoomModId));
        }
        if (!enabled.Contains(LanModId)) return;
        foreach (var mod in enabledMods.Where(IsOtherLanMod))
        {
            issues.Add(new(IssueLevel.Warning,
                $"“{mod.Name}”也是局域网联机 MOD，和启动器自带的“局域网联机”重复，可能互相冲突；游戏还会把它算作影响玩法的 MOD，安卓或没装它的玩家加入时会提示“模组不匹配”。建议在配置里取消勾选。",
                mod.Id));
        }
        foreach (var mod in (unmanagedGameMods ?? []).Where(IsOtherLanMod))
        {
            issues.Add(new(IssueLevel.Warning,
                $"游戏的 mods 文件夹里手动放了局域网联机 MOD“{mod.Name}”，和启动器自带的“局域网联机”重复，可能互相冲突；安卓或没装它的玩家加入时会提示“模组不匹配”。建议把它移出 mods 文件夹。"));
        }
    }

    /// <summary>A third-party LAN MOD, recognised by a separate "LAN" word in its ID or name (e.g.
    /// SlayTheSpire2.LAN.Multiplayer.Reforged, sts2_lan_connect) or "局域网" in its name.</summary>
    internal static bool IsOtherLanMod(ModManifest mod)
    {
        if (mod.Id.Equals(LanModId, StringComparison.OrdinalIgnoreCase)) return false;
        static bool HasLanWord(string text) =>
            System.Text.RegularExpressions.Regex.Split(text, "[^A-Za-z0-9]+").Any(w => w.Equals("lan", StringComparison.OrdinalIgnoreCase));
        return HasLanWord(mod.Id) || HasLanWord(mod.Name) || mod.Name.Contains("局域网", StringComparison.Ordinal);
    }
}
