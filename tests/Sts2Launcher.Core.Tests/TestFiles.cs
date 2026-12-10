using System.IO.Compression;
using System.Text.Json;
using Sts2Launcher.Core;
using Sts2Launcher.Core.IO;

namespace Sts2Launcher.Core.Tests;

/// <summary>A temporary folder deleted after each test.</summary>
public sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sts2launcher-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Sub(params string[] parts)
    {
        string full = System.IO.Path.Combine([Path, .. parts]);
        Directory.CreateDirectory(full);
        return full;
    }

    public void Dispose() => FileUtil.DeleteDirectory(Path);
}

/// <summary>Builds synthetic game and MOD folders. No real game data is used.</summary>
public static class TestFiles
{
    public static string Game(string dir, string version = "v0.113.1")
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(System.IO.Path.Combine(dir, GameConstants.ExeName), "exe");
        File.WriteAllText(System.IO.Path.Combine(dir, GameConstants.PckName), "pck");
        string data = System.IO.Path.Combine(dir, GameConstants.DataDirName);
        Directory.CreateDirectory(data);
        File.WriteAllText(System.IO.Path.Combine(data, GameConstants.MainAssemblyName), "dll-" + version);
        File.WriteAllText(System.IO.Path.Combine(dir, GameConstants.ReleaseInfoName),
            JsonSerializer.Serialize(new { commit = "abc", version, branch = "public" }));
        return dir;
    }

    public static string Mod(string dir, string id, string version = "1.0.0", object[]? dependencies = null, string? minGameVersion = null)
    {
        Directory.CreateDirectory(dir);
        var manifest = new Dictionary<string, object?>
        {
            ["id"] = id,
            ["name"] = id + " name",
            ["version"] = version,
            ["has_dll"] = true,
            ["has_pck"] = false,
            ["dependencies"] = dependencies ?? [],
        };
        if (minGameVersion != null) manifest["min_game_version"] = minGameVersion;
        File.WriteAllText(System.IO.Path.Combine(dir, id + ".json"), JsonSerializer.Serialize(manifest));
        File.WriteAllText(System.IO.Path.Combine(dir, id + ".dll"), "dll " + id);
        return dir;
    }

    public static string Zip(string sourceDir, string zipPath)
    {
        if (File.Exists(zipPath)) File.Delete(zipPath);
        ZipFile.CreateFromDirectory(sourceDir, zipPath);
        return zipPath;
    }

    public static string ZipWithEntry(string zipPath, string entryName, string content)
    {
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry(entryName).Open());
        writer.Write(content);
        return zipPath;
    }
}
