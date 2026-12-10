using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using SteamKit2;
using SteamKit2.Internal;

namespace Sts2Launcher.Core.Steam.Cloud;

public sealed class SteamCloudException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Steam Cloud through the same "Cloud" service the Steam client uses.</summary>
public sealed class SteamCloudRemote(SteamSession session, bool includeSettings = false) : ICloudRemote
{
    private const uint AllPlatforms = 0xFFFFFFFF;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(2) };

    private SteamKit2.Internal.Cloud Service => session.Unified.CreateService<SteamKit2.Internal.Cloud>();
    private static uint AppId => GameConstants.SteamAppId;

    public async Task<IReadOnlyList<RemoteCloudFile>> ListAsync(CancellationToken ct)
    {
        session.EnsureLoggedOn();
        var response = await Service.GetAppFileChangelist(new CCloud_GetAppFileChangelist_Request { appid = AppId })
            .ToTask().WaitAsync(ct);
        Ensure(response.Result, "读取云存档列表");
        var body = response.Body;

        var files = new List<RemoteCloudFile>();
        foreach (var f in body.files)
        {
            if (f.persist_state == ECloudStoragePersistState.k_ECloudStoragePersistStateDeleted) continue;
            string prefix = f.path_prefix_index < body.path_prefixes.Count ? body.path_prefixes[(int)f.path_prefix_index] : "";
            string machine = f.machine_name_index < body.machine_names.Count ? body.machine_names[(int)f.machine_name_index] : "";
            string remotePath = JoinPath(prefix, f.file_name);
            string? local = CloudPaths.ToLocal(remotePath, includeSettings);
            if (local == null) continue;
            files.Add(new RemoteCloudFile(remotePath, local, f.raw_file_size,
                DateTimeOffset.FromUnixTimeSeconds((long)f.time_stamp), Convert.ToHexStringLower(f.sha_file ?? []), machine));
        }
        return files;
    }

    public async Task DownloadAsync(RemoteCloudFile file, string destination, CancellationToken ct)
    {
        session.EnsureLoggedOn();
        var response = await Service.ClientFileDownload(new CCloud_ClientFileDownload_Request { appid = AppId, filename = file.RemotePath })
            .ToTask().WaitAsync(ct);
        Ensure(response.Result, "获取下载地址 " + file.LocalPath);
        var info = response.Body;
        if (info.encrypted) throw new SteamCloudException($"{file.LocalPath} 在云端是加密的，无法下载。");

        using var request = new HttpRequestMessage(HttpMethod.Get, (info.use_https ? "https://" : "http://") + info.url_host + info.url_path);
        foreach (var header in info.request_headers) request.Headers.TryAddWithoutValidation(header.name, header.value);
        using var reply = await Http.SendAsync(request, ct);
        if (!reply.IsSuccessStatusCode) throw new SteamCloudException($"下载 {file.LocalPath} 失败：HTTP {(int)reply.StatusCode}");
        byte[] bytes = await reply.Content.ReadAsByteArrayAsync(ct);
        if (info.raw_file_size != info.file_size) bytes = Unzip(bytes, file.LocalPath);

        if (bytes.Length != file.Size)
        {
            throw new SteamCloudException($"{file.LocalPath} 下载后大小不对（应为 {file.Size}，实际 {bytes.Length}）。");
        }
        if (file.Sha1.Length > 0 && !string.Equals(Convert.ToHexStringLower(SHA1.HashData(bytes)), file.Sha1, StringComparison.OrdinalIgnoreCase))
        {
            throw new SteamCloudException($"{file.LocalPath} 下载后校验不通过。");
        }
        await File.WriteAllBytesAsync(destination, bytes, ct);
    }

    public async Task UploadAsync(IReadOnlyList<(string RemotePath, string LocalFile)> files, CancellationToken ct)
    {
        session.EnsureLoggedOn();
        if (files.Count == 0) return;
        var batchRequest = new CCloud_BeginAppUploadBatch_Request { appid = AppId, machine_name = Environment.MachineName };
        batchRequest.files_to_upload.AddRange(files.Select(f => f.RemotePath));
        var batch = await Service.BeginAppUploadBatch(batchRequest).ToTask().WaitAsync(ct);
        Ensure(batch.Result, "开始上传");
        ulong batchId = batch.Body.batch_id;

        var batchResult = EResult.Fail;
        try
        {
            foreach (var (remotePath, localFile) in files)
            {
                await UploadOneAsync(remotePath, localFile, batchId, ct);
            }
            batchResult = EResult.OK;
        }
        finally
        {
            var complete = new CCloud_CompleteAppUploadBatch_Request { appid = AppId, batch_id = batchId, batch_eresult = (uint)batchResult };
            try
            {
                await Service.CompleteAppUploadBatchBlocking(complete).ToTask().WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
            }
            catch (Exception) when (batchResult != EResult.OK)
            {
                // The upload already failed; that error is the one worth showing.
            }
        }
    }

    private async Task UploadOneAsync(string remotePath, string localFile, ulong batchId, CancellationToken ct)
    {
        byte[] bytes = await File.ReadAllBytesAsync(localFile, ct);
        byte[] sha = SHA1.HashData(bytes);
        var begin = await Service.ClientBeginFileUpload(new CCloud_ClientBeginFileUpload_Request
        {
            appid = AppId,
            file_size = (uint)bytes.Length,
            raw_file_size = (uint)bytes.Length,
            file_sha = sha,
            time_stamp = (ulong)new DateTimeOffset(File.GetLastWriteTimeUtc(localFile)).ToUnixTimeSeconds(),
            filename = remotePath,
            platforms_to_sync = AllPlatforms,
            cell_id = session.CellId,
            can_encrypt = false,
            is_shared_file = false,
            upload_batch_id = batchId,
        }).ToTask().WaitAsync(ct);

        // Steam already has exactly this file.
        if (begin.Result == EResult.DuplicateRequest && begin.Body.block_requests.Count == 0) return;
        Ensure(begin.Result, "开始上传 " + remotePath);
        if (begin.Body.encrypt_file) throw new SteamCloudException($"Steam 要求加密上传 {remotePath}，暂不支持。");
        if (begin.Body.block_requests.Count == 0) throw new SteamCloudException($"Steam 没有给出 {remotePath} 的上传地址。");

        bool ok = false;
        try
        {
            foreach (var block in begin.Body.block_requests)
            {
                byte[] body = block.explicit_body_data is { Length: > 0 } explicitBody
                    ? explicitBody
                    : bytes.AsSpan((int)block.block_offset, (int)block.block_length).ToArray();
                var method = block.http_method switch
                {
                    0 or 4 => HttpMethod.Put,
                    3 => HttpMethod.Post,
                    _ => throw new SteamCloudException($"不支持的上传方式 {block.http_method}"),
                };
                using var request = new HttpRequestMessage(method, (block.use_https ? "https://" : "http://") + block.url_host + block.url_path)
                {
                    Content = new ByteArrayContent(body),
                };
                foreach (var header in block.request_headers)
                {
                    if (header.name.Equals("Host", StringComparison.OrdinalIgnoreCase)
                        || header.name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
                    if (header.name.StartsWith("Content-", StringComparison.OrdinalIgnoreCase))
                    {
                        request.Content.Headers.TryAddWithoutValidation(header.name, header.value);
                    }
                    else
                    {
                        request.Headers.TryAddWithoutValidation(header.name, header.value);
                    }
                }
                using var reply = await Http.SendAsync(request, ct);
                if (!reply.IsSuccessStatusCode) throw new SteamCloudException($"上传 {remotePath} 失败：HTTP {(int)reply.StatusCode}");
            }
            ok = true;
        }
        catch
        {
            // Tell Steam this transfer failed; the original error is the one to report.
            try { await CommitAsync(remotePath, sha, succeeded: false); } catch (Exception) { }
            throw;
        }

        var commit = await CommitAsync(remotePath, sha, succeeded: true).WaitAsync(ct);
        if (!ok || commit.Result != EResult.OK || !commit.Body.file_committed)
        {
            throw new SteamCloudException($"Steam 没有确认 {remotePath} 上传成功（{commit.Result}）。");
        }
    }

    private Task<SteamUnifiedMessages.ServiceMethodResponse<CCloud_ClientCommitFileUpload_Response>> CommitAsync(
        string remotePath, byte[] sha, bool succeeded) =>
        Service.ClientCommitFileUpload(new CCloud_ClientCommitFileUpload_Request
        {
            transfer_succeeded = succeeded,
            appid = AppId,
            file_sha = sha,
            filename = remotePath,
        }).ToTask().WaitAsync(TimeSpan.FromSeconds(60));

    private static byte[] Unzip(byte[] bytes, string name)
    {
        if (bytes.Length < 4 || bytes[0] != 0x50 || bytes[1] != 0x4B) return bytes;
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        var entry = archive.Entries.FirstOrDefault() ?? throw new SteamCloudException($"{name} 的压缩数据是空的。");
        if (entry.Length > 256L * 1024 * 1024) throw new SteamCloudException($"{name} 解压后太大。");
        using var stream = entry.Open();
        using var output = new MemoryStream();
        stream.CopyTo(output);
        return output.ToArray();
    }

    private static string JoinPath(string prefix, string name)
    {
        if (string.IsNullOrEmpty(prefix)) return name;
        return prefix.EndsWith('/') ? prefix + name : prefix + "/" + name;
    }

    private static void Ensure(EResult result, string what)
    {
        if (result != EResult.OK) throw new SteamCloudException($"{what}失败：{result}");
    }
}
