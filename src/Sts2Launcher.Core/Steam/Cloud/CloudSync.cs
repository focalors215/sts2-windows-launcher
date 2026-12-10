using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Sts2Launcher.Core.IO;

namespace Sts2Launcher.Core.Steam.Cloud;

/// <summary>Result of a pull or push, for the log.</summary>
public sealed record CloudSyncResult(int Transferred, int Unchanged, string? BackupFile)
{
    public override string ToString() => Transferred == 0
        ? "没有需要同步的文件。"
        : $"同步了 {Transferred} 个文件，{Unchanged} 个没变。" + (BackupFile != null ? $"\n本地原存档已备份到 {BackupFile}" : "");
}

/// <summary>
/// Pulls Steam Cloud saves into a local account folder and pushes local saves back, never silently overwriting a change:
/// a file changed on both sides since the last sync is a conflict unless the user forces one direction.
/// Before a pull overwrites anything, the local saves are backed up: through <paramref name="backup"/> (a save snapshot)
/// when given, otherwise into a zip in the state folder.
/// </summary>
public sealed class CloudSync(
    ICloudRemote remote, string accountRoot, string stateDir, bool includeSettings = false, Func<string?>? backup = null)
{
    public string AccountRoot { get; } = Path.GetFullPath(accountRoot);
    private string BaselineFile => Path.Combine(stateDir, "baseline.json");
    public string BackupDir => Path.Combine(stateDir, "backups");

    public async Task<IReadOnlyList<CloudFileStatus>> CompareAsync(CancellationToken ct)
    {
        var remoteFiles = await remote.ListAsync(ct);
        var local = await Task.Run(() => ScanLocal(ct), ct);
        return Compare(Filter(remoteFiles), local, LoadBaseline());
    }

    /// <summary>Downloads cloud files that changed since the last sync. With <paramref name="force"/>, cloud wins every conflict.</summary>
    public async Task<CloudSyncResult> PullAsync(bool force, IProgress<string>? progress, CancellationToken ct)
    {
        progress?.Report("正在读取云端文件列表…");
        var remoteFiles = Filter(await remote.ListAsync(ct));
        var local = await Task.Run(() => ScanLocal(ct), ct);
        var baseline = LoadBaseline();
        var (downloads, conflicts) = PlanDownloads(remoteFiles, local, baseline, force);
        if (conflicts.Count > 0) throw new CloudConflictException(conflicts);
        if (downloads.Count == 0)
        {
            SaveBaseline(local, remoteFiles);
            return new CloudSyncResult(0, remoteFiles.Count, null);
        }

        string? backupFile = local.Count > 0 ? await Task.Run(() => backup != null ? backup() : Backup(local, "pull"), ct) : null;
        string staging = Path.Combine(stateDir, "staging-" + Guid.NewGuid().ToString("N"));
        try
        {
            for (int i = 0; i < downloads.Count; i++)
            {
                var file = downloads[i];
                progress?.Report($"正在下载 {i + 1}/{downloads.Count}：{file.LocalPath}");
                string temp = CloudPaths.Resolve(staging, file.LocalPath);
                Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
                await remote.DownloadAsync(file, temp, ct);
            }
            // Only touch real saves once everything downloaded and checked out.
            foreach (var file in downloads)
            {
                string target = CloudPaths.Resolve(AccountRoot, file.LocalPath);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(CloudPaths.Resolve(staging, file.LocalPath), target, overwrite: true);
                File.SetLastWriteTimeUtc(target, file.Timestamp.UtcDateTime);
            }
        }
        finally
        {
            if (Directory.Exists(staging)) FileUtil.DeleteDirectory(staging);
        }
        SaveBaseline(ScanLocal(ct), remoteFiles);
        return new CloudSyncResult(downloads.Count, remoteFiles.Count - downloads.Count, backupFile);
    }

    /// <summary>Uploads local files that changed since the last sync. With <paramref name="force"/>, local wins every conflict.</summary>
    public async Task<CloudSyncResult> PushAsync(bool force, IProgress<string>? progress, CancellationToken ct)
    {
        progress?.Report("正在读取云端文件列表…");
        var remoteFiles = Filter(await remote.ListAsync(ct));
        var local = await Task.Run(() => ScanLocal(ct), ct);
        var (uploads, conflicts) = PlanUploads(local, remoteFiles, LoadBaseline(), force);
        if (conflicts.Count > 0) throw new CloudConflictException(conflicts);
        if (uploads.Count > 0)
        {
            progress?.Report($"正在上传 {uploads.Count} 个文件…");
            var remoteByLocal = remoteFiles.ToDictionary(r => r.LocalPath, StringComparer.OrdinalIgnoreCase);
            var items = uploads
                .Select(u => (remoteByLocal.TryGetValue(u.LocalPath, out var r) ? r.RemotePath : u.LocalPath,
                    CloudPaths.Resolve(AccountRoot, u.LocalPath)))
                .ToList();
            await remote.UploadAsync(items, ct);
            remoteFiles = Filter(await remote.ListAsync(ct));
        }
        SaveBaseline(local, remoteFiles);
        return new CloudSyncResult(uploads.Count, local.Count - uploads.Count, null);
    }

    internal static (List<RemoteCloudFile> Downloads, List<string> Conflicts) PlanDownloads(
        IReadOnlyList<RemoteCloudFile> remoteFiles, IReadOnlyList<LocalCloudFile> local,
        IReadOnlyDictionary<string, BaselineEntry> baseline, bool force)
    {
        var localByPath = local.ToDictionary(l => l.LocalPath, StringComparer.OrdinalIgnoreCase);
        var downloads = new List<RemoteCloudFile>();
        var conflicts = new List<string>();
        foreach (var r in remoteFiles)
        {
            localByPath.TryGetValue(r.LocalPath, out var l);
            if (Same(l, r)) continue;
            baseline.TryGetValue(r.LocalPath, out var b);
            bool localChanged = l != null && (b == null || !Eq(l.Sha1, b.LocalSha1));
            bool remoteChanged = b == null || !Eq(r.Sha1, b.RemoteSha1);
            if (!force && localChanged)
            {
                if (remoteChanged) conflicts.Add(r.LocalPath);
                continue;
            }
            downloads.Add(r);
        }
        return (downloads, conflicts);
    }

    internal static (List<LocalCloudFile> Uploads, List<string> Conflicts) PlanUploads(
        IReadOnlyList<LocalCloudFile> local, IReadOnlyList<RemoteCloudFile> remoteFiles,
        IReadOnlyDictionary<string, BaselineEntry> baseline, bool force)
    {
        var remoteByPath = remoteFiles.ToDictionary(r => r.LocalPath, StringComparer.OrdinalIgnoreCase);
        var uploads = new List<LocalCloudFile>();
        var conflicts = new List<string>();
        foreach (var l in local)
        {
            remoteByPath.TryGetValue(l.LocalPath, out var r);
            if (Same(l, r)) continue;
            baseline.TryGetValue(l.LocalPath, out var b);
            bool localChanged = b == null || !Eq(l.Sha1, b.LocalSha1);
            bool remoteChanged = b == null
                ? r != null && !Eq(l.Sha1, r.Sha1)
                : r == null ? b.RemoteSha1.Length > 0 : !Eq(r.Sha1, b.RemoteSha1);
            if (!force && localChanged && remoteChanged)
            {
                conflicts.Add(l.LocalPath);
                continue;
            }
            if (force || localChanged || r == null) uploads.Add(l);
        }
        return (uploads, conflicts);
    }

    internal static List<CloudFileStatus> Compare(
        IReadOnlyList<RemoteCloudFile> remoteFiles, IReadOnlyList<LocalCloudFile> local, IReadOnlyDictionary<string, BaselineEntry> baseline)
    {
        var rows = new Dictionary<string, (LocalCloudFile? L, RemoteCloudFile? R)>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in local) rows[l.LocalPath] = (l, null);
        foreach (var r in remoteFiles) rows[r.LocalPath] = (rows.TryGetValue(r.LocalPath, out var e) ? e.L : null, r);

        return rows.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv =>
        {
            var (l, r) = kv.Value;
            baseline.TryGetValue(kv.Key, out var b);
            CloudFileState state;
            if (Same(l, r)) state = CloudFileState.Same;
            else if (r == null) state = CloudFileState.OnlyLocal;
            else if (l == null) state = CloudFileState.OnlyCloud;
            else
            {
                bool localChanged = b == null || !Eq(l.Sha1, b.LocalSha1);
                bool remoteChanged = b == null || !Eq(r.Sha1, b.RemoteSha1);
                state = localChanged && remoteChanged ? CloudFileState.Conflict
                    : localChanged ? CloudFileState.LocalNewer
                    : CloudFileState.CloudNewer;
            }
            return new CloudFileStatus(kv.Key, l, r, state);
        }).ToList();
    }

    internal List<LocalCloudFile> ScanLocal(CancellationToken ct = default)
    {
        var result = new List<LocalCloudFile>();
        if (!Directory.Exists(AccountRoot)) return result;
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 5, IgnoreInaccessible = true };
        foreach (string file in Directory.EnumerateFiles(AccountRoot, "*", options))
        {
            ct.ThrowIfCancellationRequested();
            string relative = Path.GetRelativePath(AccountRoot, file).Replace(Path.DirectorySeparatorChar, '/');
            if (!CloudPaths.IsSupported(relative, includeSettings) || FileUtil.IsReparsePoint(file)) continue;
            var info = new FileInfo(file);
            result.Add(new LocalCloudFile(relative, info.Length, Sha1Hex(file), info.LastWriteTimeUtc));
        }
        return result;
    }

    private List<RemoteCloudFile> Filter(IReadOnlyList<RemoteCloudFile> files) =>
        files.Where(f => CloudPaths.IsSupported(f.LocalPath, includeSettings)).ToList();

    private string Backup(IReadOnlyList<LocalCloudFile> local, string reason)
    {
        Directory.CreateDirectory(BackupDir);
        string zip = Path.Combine(BackupDir, $"saves-before-{reason}-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
        foreach (var file in local)
        {
            archive.CreateEntryFromFile(CloudPaths.Resolve(AccountRoot, file.LocalPath), file.LocalPath);
        }
        return zip;
    }

    private Dictionary<string, BaselineEntry> LoadBaseline()
    {
        try
        {
            if (File.Exists(BaselineFile))
            {
                var data = JsonSerializer.Deserialize<Dictionary<string, BaselineEntry>>(File.ReadAllText(BaselineFile));
                if (data != null) return new Dictionary<string, BaselineEntry>(data, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (JsonException)
        {
            // A broken baseline only means every difference is treated as new; conflicts are still detected.
        }
        return new Dictionary<string, BaselineEntry>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Records files that are identical on both sides as synced. Files still different keep their previous entry,
    /// so a local change skipped by a pull is still uploaded by the next push.
    /// </summary>
    private void SaveBaseline(IReadOnlyList<LocalCloudFile> local, IReadOnlyList<RemoteCloudFile> remoteFiles)
    {
        var data = LoadBaseline();
        var localByPath = local.ToDictionary(l => l.LocalPath, StringComparer.OrdinalIgnoreCase);
        var remoteByPath = remoteFiles.ToDictionary(r => r.LocalPath, StringComparer.OrdinalIgnoreCase);
        foreach (string gone in data.Keys.Where(k => !localByPath.ContainsKey(k) && !remoteByPath.ContainsKey(k)).ToList())
        {
            data.Remove(gone);
        }
        foreach (var r in remoteFiles)
        {
            if (localByPath.TryGetValue(r.LocalPath, out var l) && Same(l, r)) data[r.LocalPath] = new BaselineEntry(l.Sha1, r.Sha1);
        }
        Directory.CreateDirectory(stateDir);
        FileUtil.WriteAllTextAtomic(BaselineFile, JsonSerializer.Serialize(data));
    }

    private static bool Same(LocalCloudFile? l, RemoteCloudFile? r) =>
        l != null && r != null && Eq(l.Sha1, r.Sha1) && (r.Size < 0 || l.Size == r.Size);

    private static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    internal static string Sha1Hex(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA1.HashData(stream));
    }
}
