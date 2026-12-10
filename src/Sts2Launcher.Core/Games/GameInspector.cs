using System.Text.Json;
using Sts2Launcher.Core.IO;

namespace Sts2Launcher.Core.Games;

public sealed record GameInspection(
    string Directory,
    bool IsValid,
    IReadOnlyList<string> Problems,
    string? Version,
    string? Commit,
    string? Branch,
    string? MainAssemblySha256)
{
    public string DisplayVersion => Version ?? "未知版本";
}

/// <summary>Checks that a folder holds a copy of the game that runs on this platform and reads its version.</summary>
public static class GameInspector
{
    public static GameInspection Inspect(string directory, bool computeHash = true)
    {
        var problems = new List<string>();
        if (!Directory.Exists(directory))
        {
            return new GameInspection(directory, false, ["文件夹不存在。"], null, null, null, null);
        }
        var platform = GamePlatform.Current;
        var layout = GameLayout.Of(directory);

        if (File.Exists(Path.Combine(directory, GameConstants.AndroidBodyManifestName)))
        {
            problems.Add("这是安卓专用的游戏包（贴图和电脑版运行库已被删除），电脑上无法运行。请使用电脑版游戏文件。");
        }
        if (layout.IsMacApp != platform.IsMac)
        {
            problems.Add(platform.IsMac
                ? "这是 Windows 版游戏，Mac 上无法运行。请使用 macOS 版游戏文件。"
                : "这是 macOS 版游戏，Windows 上无法运行。请使用 Windows 版游戏文件。");
        }
        if (!File.Exists(layout.Executable))
        {
            problems.Add($"缺少 {Relative(layout.Executable)}。");
        }
        if (!File.Exists(layout.PckPath))
        {
            problems.Add($"缺少 {Relative(layout.PckPath)}。");
        }
        string dll = layout.MainAssembly;
        bool hasDll = File.Exists(dll);
        if (!hasDll)
        {
            problems.Add($"缺少 {Relative(dll)}。");
        }

        string Relative(string path) => Path.GetRelativePath(directory, path);

        string? version = null, commit = null, branch = null;
        string releaseInfo = layout.ReleaseInfoPath;
        if (File.Exists(releaseInfo))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(releaseInfo));
                version = ReadString(doc.RootElement, "version");
                commit = ReadString(doc.RootElement, "commit");
                branch = ReadString(doc.RootElement, "branch");
            }
            catch (JsonException)
            {
                problems.Add($"{GameConstants.ReleaseInfoName} 无法解析。");
            }
        }

        string? sha = computeHash && hasDll ? FileUtil.Sha256(dll) : null;
        return new GameInspection(directory, problems.Count == 0, problems, version, commit, branch, sha);
    }

    /// <summary>Finds the game root inside an extracted archive (the archive may wrap it in one or more folders).</summary>
    public static string? FindGameRoot(string extractedRoot, int maxDepth = 3)
    {
        if (File.Exists(Path.Combine(extractedRoot, GameConstants.ExeName))
            || File.Exists(Path.Combine(extractedRoot, GameConstants.AndroidBodyManifestName))
            || GameLayout.FindAppBundle(extractedRoot) != null)
        {
            return extractedRoot;
        }
        if (maxDepth == 0) return null;
        foreach (string dir in Directory.EnumerateDirectories(extractedRoot))
        {
            // Finder adds this folder of metadata to the zips it makes.
            if (Path.GetFileName(dir) == "__MACOSX") continue;
            string? found = FindGameRoot(dir, maxDepth - 1);
            if (found != null) return found;
        }
        return null;
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
