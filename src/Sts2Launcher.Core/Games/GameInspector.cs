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

/// <summary>Checks that a folder holds a runnable Windows copy of the game and reads its version.</summary>
public static class GameInspector
{
    public static GameInspection Inspect(string directory, bool computeHash = true)
    {
        var problems = new List<string>();
        if (!Directory.Exists(directory))
        {
            return new GameInspection(directory, false, ["文件夹不存在。"], null, null, null, null);
        }

        if (File.Exists(Path.Combine(directory, GameConstants.AndroidBodyManifestName)))
        {
            problems.Add("这是安卓专用的游戏包（贴图和 Windows 运行库已被删除），电脑上无法运行。请使用电脑版游戏文件。");
        }
        if (!File.Exists(Path.Combine(directory, GameConstants.ExeName)))
        {
            problems.Add($"缺少 {GameConstants.ExeName}。");
        }
        if (!File.Exists(Path.Combine(directory, GameConstants.PckName)))
        {
            problems.Add($"缺少 {GameConstants.PckName}。");
        }
        string dll = Path.Combine(directory, GameConstants.DataDirName, GameConstants.MainAssemblyName);
        bool hasDll = File.Exists(dll);
        if (!hasDll)
        {
            problems.Add($"缺少 {GameConstants.DataDirName}\\{GameConstants.MainAssemblyName}。");
        }

        string? version = null, commit = null, branch = null;
        string releaseInfo = Path.Combine(directory, GameConstants.ReleaseInfoName);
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
            || File.Exists(Path.Combine(extractedRoot, GameConstants.AndroidBodyManifestName)))
        {
            return extractedRoot;
        }
        if (maxDepth == 0) return null;
        foreach (string dir in Directory.EnumerateDirectories(extractedRoot))
        {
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
