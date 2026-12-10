using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Sts2Launcher.Core.IO;

namespace Sts2Launcher.Core.Saves;

public sealed record SaveSnapshot(string Id, string FilePath, DateTimeOffset CreatedAt, string Reason, int FileCount, long Size)
{
    public string CreatedText => CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    public string SizeText => Steam.GameDownloader.FormatSize((ulong)Size);

    public string ReasonText => Reason switch
    {
        SaveSnapshots.ManualReason => "手动",
        SaveSnapshots.BeforeRestoreReason => "恢复快照前自动保存",
        "before-steam-pull" => "下载 Steam 云存档前",
        "before-webdav-pull" => "下载 WebDAV 存档前",
        "before-launch" => "启动游戏前",
        "before-unlock-all" => "全部解锁前",
        _ => Reason,
    };
}

/// <summary>
/// Zipped copies of the whole offline save folder that can be restored later.
/// The format matches the Android launcher's snapshots (a <c>sts2_local_save_snapshot.json</c> entry listing every file),
/// so snapshots can be moved between the two. Restoring first snapshots the current saves, and checks every entry
/// (paths, sizes, CRCs) before touching anything.
/// </summary>
public sealed class SaveSnapshots
{
    public const string ManualReason = "manual";
    public const string BeforeRestoreReason = "before-restore";
    public const int DefaultRetention = 5;
    private const string MetadataEntry = "sts2_local_save_snapshot.json";
    private const string MetadataType = "sts2_local_save_snapshot";
    private const int MaxFiles = 5000;
    private const long MaxTotalBytes = 1024L * 1024 * 1024;

    private readonly Func<bool> _gameRunning;

    public SaveSnapshots(string saveFolder, string snapshotDir, Func<bool>? gameRunning = null)
    {
        SaveFolder = Path.GetFullPath(saveFolder);
        SnapshotDir = Path.GetFullPath(snapshotDir);
        _gameRunning = gameRunning ?? IsGameRunning;
    }

    public string SaveFolder { get; }

    public string SnapshotDir { get; }

    private string SettingsFile => Path.Combine(SnapshotDir, "settings.json");

    /// <summary>How many snapshots to keep (1–50); older ones are deleted after each new snapshot.</summary>
    public int Retention
    {
        get
        {
            try
            {
                if (File.Exists(SettingsFile)
                    && JsonNode.Parse(File.ReadAllText(SettingsFile))?["retention_limit"]?.GetValue<int>() is int value)
                {
                    return Math.Clamp(value, 1, 50);
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or IOException)
            {
                // Fall back to the default.
            }
            return DefaultRetention;
        }
        set
        {
            Directory.CreateDirectory(SnapshotDir);
            FileUtil.WriteAllTextAtomic(SettingsFile, new JsonObject { ["retention_limit"] = Math.Clamp(value, 1, 50) }.ToJsonString());
            Prune();
        }
    }

    public bool HasSaves() => ListSaveFiles().Count > 0;

    /// <summary>Snapshots, newest first. Damaged archives are left alone and not listed.</summary>
    public IReadOnlyList<SaveSnapshot> List()
    {
        var result = new List<SaveSnapshot>();
        if (!Directory.Exists(SnapshotDir)) return result;
        foreach (string file in Directory.EnumerateFiles(SnapshotDir, "*.zip"))
        {
            try
            {
                result.Add(Read(file));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or InvalidOperationException or UnauthorizedAccessException)
            {
                // Not a usable recovery point.
            }
        }
        return result.OrderByDescending(s => s.CreatedAt).ToList();
    }

    /// <summary>Takes a snapshot. Returns null (or throws, if <paramref name="requireFiles"/>) when there are no saves yet.</summary>
    public SaveSnapshot? Create(string reason, bool requireFiles = false) => Create(reason, requireFiles, prune: true);

    public SaveSnapshot Restore(string id)
    {
        if (_gameRunning()) throw new InvalidOperationException("游戏正在运行，请先退出游戏再恢复存档。");
        string file = Resolve(id);
        if (!File.Exists(file)) throw new FileNotFoundException("快照不存在：" + id);
        var snapshot = Read(file);

        string suffix = Guid.NewGuid().ToString("N")[..8];
        string staging = Path.Combine(SnapshotDir, ".staging-" + suffix);
        string rollback = SaveFolder.TrimEnd(Path.DirectorySeparatorChar) + ".restore-" + suffix;
        try
        {
            Extract(file, staging);
            if (HasSaves()) Create(BeforeRestoreReason, requireFiles: true, prune: false);

            Directory.CreateDirectory(Path.GetDirectoryName(SaveFolder)!);
            bool hadSaves = Directory.Exists(SaveFolder);
            if (hadSaves) Directory.Move(SaveFolder, rollback);
            try
            {
                FileUtil.CopyDirectory(staging, SaveFolder);
            }
            catch
            {
                if (hadSaves)
                {
                    if (Directory.Exists(SaveFolder)) FileUtil.DeleteDirectory(SaveFolder);
                    Directory.Move(rollback, SaveFolder);
                }
                throw;
            }
            if (hadSaves) FileUtil.DeleteDirectory(rollback);
        }
        finally
        {
            if (Directory.Exists(staging)) FileUtil.DeleteDirectory(staging);
        }
        Prune();
        return snapshot;
    }

    public void Delete(string id)
    {
        string file = Resolve(id);
        if (File.Exists(file)) File.Delete(file);
    }

    private SaveSnapshot? Create(string reason, bool requireFiles, bool prune)
    {
        var files = ListSaveFiles();
        if (files.Count == 0)
        {
            if (requireFiles) throw new InvalidOperationException("存档文件夹里还没有存档：" + SaveFolder);
            return null;
        }
        if (files.Count > MaxFiles) throw new InvalidOperationException("存档文件夹里文件太多，已停止快照：" + SaveFolder);

        Directory.CreateDirectory(SnapshotDir);
        string cleanReason = Sanitize(reason, "snapshot");
        var created = DateTimeOffset.Now;
        string baseName = created.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + cleanReason;
        string target = Path.Combine(SnapshotDir, baseName + ".zip");
        for (int i = 2; File.Exists(target); i++) target = Path.Combine(SnapshotDir, $"{baseName}-{i}.zip");

        string temp = Path.Combine(SnapshotDir, ".snapshot-" + Guid.NewGuid().ToString("N") + ".part");
        try
        {
            using (var archive = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                var metadata = new JsonObject
                {
                    ["schema"] = 1,
                    ["type"] = MetadataType,
                    ["created_at_ms"] = created.ToUnixTimeMilliseconds(),
                    ["reason"] = cleanReason,
                    ["profile_id"] = "global",
                    ["account_root"] = SaveFolder,
                    ["retention_limit"] = Retention,
                    ["file_count"] = files.Count,
                    ["paths"] = new JsonArray(files.Select(f => (JsonNode)JsonValue.Create(f)!).ToArray()),
                };
                using (var writer = new StreamWriter(archive.CreateEntry(MetadataEntry).Open()))
                {
                    writer.Write(metadata.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                }
                foreach (string relative in files)
                {
                    archive.CreateEntryFromFile(Path.Combine(SaveFolder, relative.Replace('/', Path.DirectorySeparatorChar)), relative);
                }
            }
            Read(temp);
            File.Move(temp, target);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
        if (prune) Prune();
        return Read(target);
    }

    private List<string> ListSaveFiles()
    {
        var result = new List<string>();
        if (!Directory.Exists(SaveFolder)) return result;
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 8, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (string file in Directory.EnumerateFiles(SaveFolder, "*", options))
        {
            string relative = Path.GetRelativePath(SaveFolder, file).Replace(Path.DirectorySeparatorChar, '/');
            if (IsValidPath(relative)) result.Add(relative);
        }
        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    private void Prune()
    {
        int keep = Retention;
        foreach (var old in List().Skip(keep))
        {
            try
            {
                File.Delete(old.FilePath);
            }
            catch (IOException)
            {
                // Try again after the next snapshot.
            }
        }
    }

    private string Resolve(string id)
    {
        if (!FileUtil.IsSafeName(id) || !id.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("快照编号无效：" + id);
        return Path.Combine(SnapshotDir, id);
    }

    private static SaveSnapshot Read(string file)
    {
        using var archive = ZipFile.OpenRead(file);
        var (metadata, paths) = Validate(archive);
        long created = metadata["created_at_ms"]?.GetValue<long>() ?? 0;
        string reason = metadata["reason"]?.GetValue<string>() ?? "snapshot";
        return new SaveSnapshot(Path.GetFileName(file), file, DateTimeOffset.FromUnixTimeMilliseconds(created), reason, paths.Count, new FileInfo(file).Length);
    }

    /// <summary>Checks the metadata and that the archive holds exactly the listed files, with safe paths.</summary>
    private static (JsonNode Metadata, HashSet<string> Paths) Validate(ZipArchive archive)
    {
        var metaEntry = archive.GetEntry(MetadataEntry) ?? throw new InvalidDataException("快照缺少说明文件。");
        if (metaEntry.Length > 4 * 1024 * 1024) throw new InvalidDataException("快照说明文件太大。");
        JsonNode metadata;
        using (var reader = new StreamReader(metaEntry.Open()))
        {
            metadata = JsonNode.Parse(reader.ReadToEnd()) ?? throw new InvalidDataException("快照说明文件无效。");
        }
        var list = metadata["paths"] as JsonArray;
        if (metadata["schema"]?.GetValue<int>() != 1 || metadata["type"]?.GetValue<string>() != MetadataType
            || list == null || list.Count == 0 || metadata["file_count"]?.GetValue<int>() != list.Count)
        {
            throw new InvalidDataException("快照说明文件无效。");
        }
        var expected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in list)
        {
            string path = node?.GetValue<string>() ?? "";
            if (!IsValidPath(path) || path == MetadataEntry || !expected.Add(path)) throw new InvalidDataException("快照里的路径无效：" + path);
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName == MetadataEntry) continue;
            if (entry.FullName.EndsWith('/'))
            {
                if (!IsValidPath(entry.FullName.TrimEnd('/'))) throw new InvalidDataException("快照里的路径无效：" + entry.FullName);
                continue;
            }
            if (!seen.Add(entry.FullName) || !expected.Contains(entry.FullName)) throw new InvalidDataException("快照里有多余的文件：" + entry.FullName);
            total += entry.Length;
            if (total > MaxTotalBytes) throw new InvalidDataException("快照太大。");
        }
        if (seen.Count != expected.Count) throw new InvalidDataException("快照缺少存档文件。");
        return (metadata, expected);
    }

    private static void Extract(string file, string destination)
    {
        using var archive = ZipFile.OpenRead(file);
        var (_, paths) = Validate(archive);
        Directory.CreateDirectory(destination);
        foreach (var entry in archive.Entries)
        {
            if (!paths.Contains(entry.FullName)) continue;
            string target = Path.GetFullPath(Path.Combine(destination, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
            if (!FileUtil.IsWithin(destination, target)) throw new InvalidDataException("快照里的路径无效：" + entry.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using (var input = entry.Open())
            using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
            {
                uint crc = 0;
                long written = 0;
                var buffer = new byte[81920];
                int read;
                while ((read = input.Read(buffer)) > 0)
                {
                    output.Write(buffer, 0, read);
                    crc = Crc32.Append(crc, buffer.AsSpan(0, read));
                    written += read;
                    if (written > entry.Length) throw new InvalidDataException("快照文件已损坏：" + entry.FullName);
                }
                if (written != entry.Length || crc != entry.Crc32) throw new InvalidDataException("快照文件已损坏（校验不符）：" + entry.FullName);
            }
            File.SetLastWriteTime(target, entry.LastWriteTime.DateTime);
        }
    }

    private static bool IsValidPath(string path) =>
        path.Length > 0 && !path.StartsWith('/') && !path.Contains('\\') && !path.Contains(':')
        && path.Split('/').All(p => p is not ("" or "." or ".."));

    internal static string Sanitize(string? value, string fallback)
    {
        string text = new string((value ?? "").Trim().ToLowerInvariant()
            .Select(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or '-' ? c : '-').ToArray());
        while (text.Contains("--")) text = text.Replace("--", "-");
        text = text.Trim('-', '.');
        return text.Length == 0 ? fallback : text;
    }

    private static bool IsGameRunning()
    {
        var processes = Process.GetProcessesByName(GameConstants.ProcessName);
        foreach (var p in processes) p.Dispose();
        return processes.Length > 0;
    }
}

/// <summary>Standard CRC-32 (the one ZIP uses).</summary>
internal static class Crc32
{
    private static readonly uint[] Table = BuildTable();

    public static uint Append(uint crc, ReadOnlySpan<byte> data)
    {
        crc = ~crc;
        foreach (byte b in data) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return ~crc;
    }

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        return table;
    }
}
