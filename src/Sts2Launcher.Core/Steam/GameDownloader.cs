using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using SteamKit2;
using SteamKit2.CDN;
using Sts2Launcher.Core.IO;
using Sts2Launcher.Core.State;

namespace Sts2Launcher.Core.Steam;

public sealed class SteamDownloadException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record DownloadProgress(string Stage, ulong BytesDone, ulong BytesTotal, int FilesDone, int FilesTotal)
{
    public double Fraction => BytesTotal == 0 ? 0 : (double)BytesDone / BytesTotal;
}

/// <summary>What was downloaded, written next to the game files so a later run can resume or recognise it.</summary>
public sealed record DownloadMarker(uint AppId, uint DepotId, ulong ManifestId, string Branch, uint BuildId, bool Complete, DateTimeOffset UpdatedAt)
{
    public const string FileName = ".sts2launcher-download.json";
}

/// <summary>
/// Downloads this platform's depot of the game from Steam's content servers, the same way the Steam client does,
/// into the launcher's games folder. Interrupted downloads resume: files already on disk with the right hash are kept.
/// </summary>
public sealed class GameDownloader(SteamSession session, LauncherPaths paths)
{
    private const int MaxAttemptsPerChunk = 6;
    private const int ParallelFiles = 4;
    private const int ParallelChunksPerFile = 4;

    public async Task<SteamAppInfo> GetAppInfoAsync(CancellationToken ct)
    {
        session.EnsureLoggedOn();
        uint appId = GameConstants.SteamAppId;
        var tokens = await session.Apps.PICSGetAccessTokens(appId, null).ToTask().WaitAsync(ct);
        var request = new SteamApps.PICSRequest(appId);
        if (tokens.AppTokens.TryGetValue(appId, out ulong token)) request.AccessToken = token;

        var result = await session.Apps.PICSGetProductInfo(request, null).ToTask().WaitAsync(ct);
        foreach (var callback in result.Results ?? [])
        {
            if (callback.Apps.TryGetValue(appId, out var app))
            {
                return SteamAppInfo.Parse(appId, app.KeyValues, GamePlatform.Current.SteamDepotId);
            }
        }
        throw new SteamDownloadException("Steam 没有返回游戏信息。可能是账号没有这个游戏，或者 Steam 暂时不可用。");
    }

    /// <summary>Where a given manifest is (or will be) downloaded. The same manifest always goes to the same folder.</summary>
    public string TargetDirectory(string branch, ulong manifestId) =>
        Path.Combine(paths.GamesDir, $"steam-{SafeSegment(branch)}-{manifestId.ToString(CultureInfo.InvariantCulture)}");

    /// <summary>Downloads <paramref name="branch"/>, or the exact <paramref name="manifestId"/> when given (older versions).</summary>
    public async Task<string> DownloadAsync(
        SteamAppInfo app, string branch, ulong? manifestId, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        session.EnsureLoggedOn();
        if (app.DepotId == 0) throw new SteamDownloadException($"在游戏信息里找不到 {GamePlatform.Current.Name} 版的内容包。");
        var branchInfo = app.FindBranch(branch);
        if (manifestId == null)
        {
            if (branchInfo == null) throw new SteamDownloadException($"没有名为 {branch} 的分支。");
            if (branchInfo.PasswordRequired) throw new SteamDownloadException("需要密码的测试分支暂不支持下载。");
            manifestId = branchInfo.ManifestId
                ?? throw new SteamDownloadException($"分支 {branch} 没有公开的清单。如果它需要密码，暂不支持。");
        }
        uint appId = app.AppId, depotId = app.DepotId;
        ulong manifest = manifestId.Value;

        string target = TargetDirectory(branch, manifest);
        Directory.CreateDirectory(target);
        WriteMarker(target, new DownloadMarker(appId, depotId, manifest, branch, branchInfo?.BuildId ?? 0, false, DateTimeOffset.Now));

        await FetchDepotAsync(appId, depotId, manifest, branch, target, progress, ct);
        WriteMarker(target, new DownloadMarker(appId, depotId, manifest, branch, branchInfo?.BuildId ?? 0, true, DateTimeOffset.Now));
        return target;
    }

    /// <summary>
    /// Downloads one depot manifest into <paramref name="target"/>: files already there with the right hash are kept.
    /// Also used for Workshop items, whose content lives in the workshop depot.
    /// </summary>
    internal async Task FetchDepotAsync(
        uint appId, uint depotId, ulong manifest, string branch, string target, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        session.EnsureLoggedOn();
        progress?.Report(new DownloadProgress("正在获取下载密钥…", 0, 0, 0, 0));
        var key = await session.Apps.GetDepotDecryptionKey(depotId, appId).ToTask().WaitAsync(ct);
        if (key.Result != EResult.OK)
        {
            throw new SteamDownloadException(key.Result == EResult.AccessDenied
                ? "这个 Steam 账号没有《杀戮尖塔 2》，不能下载。"
                : $"Steam 拒绝提供下载密钥：{key.Result}");
        }

        var pool = new CdnPool(session, appId, depotId);
        await pool.LoadServersAsync(ct);

        progress?.Report(new DownloadProgress("正在下载文件清单…", 0, 0, 0, 0));
        var depotManifest = await DownloadManifestAsync(pool, appId, depotId, manifest, branch, key.DepotKey, ct);
        await WriteManifestAsync(depotManifest, target,
            async (chunk, buffer, token) => await FetchChunkAsync(pool, depotId, key.DepotKey, chunk, buffer, token), progress, ct);
    }

    /// <summary>Fetches one chunk into <paramref name="buffer"/> and returns the number of bytes written.</summary>
    internal delegate Task<int> ChunkFetcher(DepotManifest.ChunkData chunk, byte[] buffer, CancellationToken ct);

    /// <summary>
    /// Writes the files of a decrypted manifest into <paramref name="target"/>; files already there with the right hash
    /// are kept. Chunks come from <paramref name="fetch"/>, so any authorised CDN source can use this.
    /// </summary>
    internal static async Task WriteManifestAsync(
        DepotManifest depotManifest, string target, ChunkFetcher fetch, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        if (depotManifest.Files is not { Count: > 0 } manifestFiles) throw new SteamDownloadException("文件清单是空的。");
        if (depotManifest.FilenamesEncrypted) throw new SteamDownloadException("无法解密文件清单。");
        Directory.CreateDirectory(target);

        var byPath = new Dictionary<string, DepotManifest.FileData>(StringComparer.OrdinalIgnoreCase);
        var depotFiles = new List<DepotFile>();
        var links = new List<(string Path, string Target)>();
        var executables = new List<string>();
        foreach (var f in manifestFiles)
        {
            bool isDir = f.Flags.HasFlag(EDepotFileFlag.Directory);
            if (f.Flags.HasFlag(EDepotFileFlag.Symlink))
            {
                // macOS application bundles contain links; Windows depots do not.
                if (!OperatingSystem.IsWindows() && !string.IsNullOrEmpty(f.LinkTarget)) links.Add((f.FileName, f.LinkTarget));
                continue;
            }
            if (!isDir && f.Flags.HasFlag(EDepotFileFlag.Executable)) executables.Add(f.FileName);
            depotFiles.Add(new DepotFile(f.FileName, f.TotalSize, f.FileHash ?? [], isDir));
            byPath[f.FileName] = f;
            string local = DepotPlan.LocalPath(target, f.FileName);
            Directory.CreateDirectory(isDir ? local : Path.GetDirectoryName(local)!);
        }

        progress?.Report(new DownloadProgress("正在检查已有文件…", 0, 0, 0, 0));
        var toFetch = await Task.Run(() => DepotPlan.FilesToFetch(target, depotFiles, ct), ct);
        ulong total = toFetch.Aggregate(0UL, (sum, f) => sum + f.Size);
        EnsureFreeSpace(target, total);

        long done = 0;
        int filesDone = 0;
        void Report(string stage) => progress?.Report(
            new DownloadProgress(stage, (ulong)Interlocked.Read(ref done), total, Volatile.Read(ref filesDone), toFetch.Count));
        Report("正在下载…");

        await Parallel.ForEachAsync(toFetch, new ParallelOptions { MaxDegreeOfParallelism = ParallelFiles, CancellationToken = ct },
            async (file, token) =>
            {
                var data = byPath[file.Path];
                string local = DepotPlan.LocalPath(target, file.Path);
                using (var handle = File.OpenHandle(local, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read))
                {
                    RandomAccess.SetLength(handle, (long)file.Size);
                    await Parallel.ForEachAsync(data.Chunks,
                        new ParallelOptions { MaxDegreeOfParallelism = ParallelChunksPerFile, CancellationToken = token },
                        async (chunk, chunkToken) =>
                        {
                            byte[] buffer = new byte[chunk.UncompressedLength];
                            int written = await fetch(chunk, buffer, chunkToken);
                            RandomAccess.Write(handle, buffer.AsSpan(0, written), (long)chunk.Offset);
                            Interlocked.Add(ref done, chunk.UncompressedLength);
                            Report("正在下载…");
                        });
                }
                if (!DepotPlan.IsComplete(local, file))
                {
                    throw new SteamDownloadException($"{file.Path} 下载后校验不通过，请重试。");
                }
                Interlocked.Increment(ref filesDone);
                Report("正在下载…");
            });

        // Permissions and links come last, so no download ever writes through a link.
        foreach (string file in executables) UnixFiles.MakeExecutable(DepotPlan.LocalPath(target, file));
        foreach (var (path, linkTarget) in links)
        {
            if (!UnixFiles.TryCreateLink(target, DepotPlan.LocalPath(target, path), linkTarget))
            {
                throw new SteamDownloadException($"清单里有不安全的链接：{path} → {linkTarget}");
            }
        }
        Report("下载完成");
    }

    public static DownloadMarker? ReadMarker(string directory)
    {
        string path = Path.Combine(directory, DownloadMarker.FileName);
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<DownloadMarker>(File.ReadAllText(path)) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void WriteMarker(string directory, DownloadMarker marker) =>
        FileUtil.WriteAllTextAtomic(Path.Combine(directory, DownloadMarker.FileName), JsonSerializer.Serialize(marker));

    private async Task<DepotManifest> DownloadManifestAsync(
        CdnPool pool, uint appId, uint depotId, ulong manifestId, string branch, byte[] depotKey, CancellationToken ct)
    {
        ulong requestCode = await session.Content.GetManifestRequestCode(depotId, appId, manifestId, branch).WaitAsync(ct);
        if (requestCode == 0)
        {
            throw new SteamDownloadException("Steam 没有给出这个版本的清单访问码。版本号（清单 ID）可能不对，或者账号没有权限。");
        }
        Exception? last = null;
        for (int attempt = 0; attempt < MaxAttemptsPerChunk; attempt++)
        {
            var server = pool.Current;
            try
            {
                return await pool.Client.DownloadManifestAsync(depotId, manifestId, requestCode, server, depotKey,
                    pool.Proxy, await pool.AuthTokenAsync(server, ct)).WaitAsync(ct);
            }
            catch (SteamKitWebRequestException ex) when (ex.StatusCode is HttpStatusCode.Forbidden && !pool.HasToken(server))
            {
                await pool.RequestAuthTokenAsync(server, ct);
                last = ex;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is not SteamDownloadException)
            {
                pool.MarkBroken(server);
                last = ex;
            }
        }
        throw new SteamDownloadException("下载文件清单失败：" + last?.Message, last);
    }

    private static async Task<int> FetchChunkAsync(
        CdnPool pool, uint depotId, byte[] depotKey, DepotManifest.ChunkData chunk, byte[] buffer, CancellationToken ct)
    {
        Exception? last = null;
        for (int attempt = 0; attempt < MaxAttemptsPerChunk; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var server = pool.Current;
            try
            {
                return await pool.Client.DownloadDepotChunkAsync(depotId, chunk, server, buffer, depotKey,
                    pool.Proxy, await pool.AuthTokenAsync(server, ct)).WaitAsync(ct);
            }
            catch (SteamKitWebRequestException ex) when (ex.StatusCode is HttpStatusCode.Forbidden && !pool.HasToken(server))
            {
                await pool.RequestAuthTokenAsync(server, ct);
                last = ex;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is not SteamDownloadException)
            {
                pool.MarkBroken(server);
                last = ex;
                await Task.Delay(TimeSpan.FromMilliseconds(250 * (attempt + 1)), ct);
            }
        }
        throw new SteamDownloadException("下载数据块失败，所有服务器都没有响应：" + last?.Message, last);
    }

    internal static void EnsureFreeSpace(string target, ulong needed)
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(target))!);
            ulong margin = 512UL * 1024 * 1024;
            if ((ulong)drive.AvailableFreeSpace < needed + margin)
            {
                throw new SteamDownloadException(
                    $"磁盘空间不够：需要约 {FormatSize(needed)}，{drive.Name} 只剩 {FormatSize((ulong)drive.AvailableFreeSpace)}。");
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException)
        {
            // Unknown drive type (network share etc.); let the write fail later if it must.
        }
    }

    public static string FormatSize(ulong bytes) => bytes switch
    {
        >= 1UL << 30 => $"{bytes / (double)(1UL << 30):0.0} GB",
        >= 1UL << 20 => $"{bytes / (double)(1UL << 20):0.0} MB",
        _ => $"{bytes / 1024.0:0} KB",
    };

    private static string SafeSegment(string text)
    {
        var chars = text.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_').ToArray();
        return chars.Length == 0 ? "branch" : new string(chars);
    }

    /// <summary>Content servers for the depot, rotated when one fails, with CDN auth tokens where a server asks for one.</summary>
    private sealed class CdnPool(SteamSession session, uint appId, uint depotId)
    {
        private readonly ConcurrentDictionary<string, Task<string?>> _tokens = new();
        private List<Server> _servers = [];
        private int _index;

        public Client Client { get; } = new(session.Client);
        public Server? Proxy { get; private set; }

        public Server Current
        {
            get
            {
                var list = _servers;
                return list[(int)((uint)Volatile.Read(ref _index) % (uint)list.Count)];
            }
        }

        public async Task LoadServersAsync(CancellationToken ct)
        {
            var servers = await session.Content.GetServersForSteamPipe(session.CellId).WaitAsync(ct);
            Proxy = servers.FirstOrDefault(s => s.UseAsProxy);
            _servers = servers
                .Where(s => (s.Type is "SteamCache" or "CDN") && (s.AllowedAppIds.Length == 0 || s.AllowedAppIds.Contains(appId)))
                .OrderBy(s => s.WeightedLoad)
                .ToList();
            if (_servers.Count == 0) throw new SteamDownloadException("Steam 没有返回可用的下载服务器。");
        }

        public void MarkBroken(Server server)
        {
            var list = _servers;
            int current = Volatile.Read(ref _index);
            if (ReferenceEquals(list[(int)((uint)current % (uint)list.Count)], server))
            {
                Interlocked.CompareExchange(ref _index, current + 1, current);
            }
        }

        public bool HasToken(Server server) => _tokens.ContainsKey(server.Host!);

        public Task<string?> AuthTokenAsync(Server server, CancellationToken ct) =>
            _tokens.TryGetValue(server.Host!, out var task) ? task.WaitAsync(ct) : Task.FromResult<string?>(null);

        public Task RequestAuthTokenAsync(Server server, CancellationToken ct) =>
            _tokens.GetOrAdd(server.Host!, async host =>
            {
                var result = await session.Content.GetCDNAuthToken(appId, depotId, host);
                return result.Result == EResult.OK ? result.Token : null;
            }).WaitAsync(ct);
    }
}
