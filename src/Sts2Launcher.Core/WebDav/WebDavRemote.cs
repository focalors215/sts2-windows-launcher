using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Sts2Launcher.Core.Steam.Cloud;

namespace Sts2Launcher.Core.WebDav;

/// <summary>
/// Saves on a WebDAV server, laid out like the Android launcher does it so both can share one folder:
/// <c>SlayTheSpire2/saves/&lt;slot&gt;/&lt;save path&gt;</c>, plus <c>.sts2re/manifest.json</c> holding each file's SHA-1.
/// Files the manifest does not vouch for are downloaded once to hash them.
/// </summary>
public sealed class WebDavRemote(WebDavClient client, string slot) : ICloudRemote
{
    public const string RootFolder = "SlayTheSpire2/saves";
    private const string MetaFolder = ".sts2re";
    private const string ManifestName = "manifest.json";
    private const long MaxFileBytes = 256L * 1024 * 1024;

    private Dictionary<string, RemoteCloudFile> _known = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, WebDavResource> _resources = new(StringComparer.OrdinalIgnoreCase);

    public string Slot { get; } = SanitizeSlot(slot);

    public string SlotFolder => RootFolder + "/" + Slot + "/";

    private string ManifestPath => SlotFolder + MetaFolder + "/" + ManifestName;

    /// <summary>Same rule as the Android launcher, so the same slot name lands in the same folder.</summary>
    public static string SanitizeSlot(string? value) => Saves.SaveSnapshots.Sanitize(value, "global");

    public async Task<IReadOnlyList<RemoteCloudFile>> ListAsync(CancellationToken ct)
    {
        var manifest = await ReadManifestAsync(ct);
        var resources = await client.ListFilesAsync(SlotFolder, ct);
        var files = new List<RemoteCloudFile>();
        var byPath = new Dictionary<string, WebDavResource>(StringComparer.OrdinalIgnoreCase);
        bool hashed = false;
        foreach (var resource in resources)
        {
            if (resource.Path.StartsWith(MetaFolder + "/", StringComparison.Ordinal)) continue;
            string? local = CloudPaths.ToLocal(resource.Path, includeSettings: true);
            if (local == null || !byPath.TryAdd(local, resource)) continue;

            string sha1 = manifest.TryGetValue(local, out var entry) && entry.Matches(resource) ? entry.Sha1 : "";
            if (sha1.Length == 0)
            {
                sha1 = await HashRemoteAsync(resource.Path, ct);
                hashed = true;
            }
            files.Add(new RemoteCloudFile(local, local, resource.Size, resource.Modified ?? DateTimeOffset.UtcNow, sha1, ""));
        }
        _known = files.ToDictionary(f => f.LocalPath, StringComparer.OrdinalIgnoreCase);
        _resources = byPath;
        if (hashed)
        {
            // Save the work for next time; a failure here only means hashing again later.
            try
            {
                await WriteManifestAsync(ct);
            }
            catch (WebDavException)
            {
            }
        }
        return files;
    }

    public async Task DownloadAsync(RemoteCloudFile file, string destination, CancellationToken ct)
    {
        await client.DownloadAsync(SlotFolder + file.RemotePath, destination, MaxFileBytes, ct);
        var info = new FileInfo(destination);
        if (file.Size >= 0 && info.Length != file.Size) throw new WebDavException($"下载的文件大小不对：{file.LocalPath}");
        if (file.Sha1.Length > 0 && !string.Equals(Sha1Hex(destination), file.Sha1, StringComparison.OrdinalIgnoreCase))
        {
            throw new WebDavException($"下载的文件校验不符，可能在下载时被改动了：{file.LocalPath}");
        }
    }

    public async Task UploadAsync(IReadOnlyList<(string RemotePath, string LocalFile)> files, CancellationToken ct)
    {
        var uploaded = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (remotePath, localFile) in files)
        {
            string local = CloudPaths.Normalize(remotePath);
            if (!CloudPaths.IsSupported(local, includeSettings: true)) throw new WebDavException("不能上传这个文件：" + remotePath);
            byte[] content = await File.ReadAllBytesAsync(localFile, ct);
            await client.UploadAsync(SlotFolder + local, content, ct);
            uploaded[local] = Convert.ToHexStringLower(SHA1.HashData(content));
        }

        // Re-list to pick up the server's sizes, dates and ETags, then record the hashes we know.
        var previous = _known;
        var previousResources = _resources;
        var resources = await client.ListFilesAsync(SlotFolder, ct);
        var known = new Dictionary<string, RemoteCloudFile>(StringComparer.OrdinalIgnoreCase);
        var byPath = new Dictionary<string, WebDavResource>(StringComparer.OrdinalIgnoreCase);
        foreach (var resource in resources)
        {
            string? local = CloudPaths.ToLocal(resource.Path, includeSettings: true);
            if (local == null || resource.Path.StartsWith(MetaFolder + "/", StringComparison.Ordinal) || !byPath.TryAdd(local, resource)) continue;
            string sha1 = uploaded.TryGetValue(local, out var hash) ? hash
                : previous.TryGetValue(local, out var old) && previousResources.TryGetValue(local, out var oldResource) && SameVersion(oldResource, resource) ? old.Sha1
                : "";
            if (sha1.Length == 0) continue;
            known[local] = new RemoteCloudFile(local, local, resource.Size, resource.Modified ?? DateTimeOffset.UtcNow, sha1, "");
        }
        _known = known;
        _resources = byPath;
        await WriteManifestAsync(ct);
    }

    private async Task<string> HashRemoteAsync(string path, CancellationToken ct)
    {
        string temp = Path.Combine(Path.GetTempPath(), "sts2launcher-dav-" + Guid.NewGuid().ToString("N"));
        try
        {
            await client.DownloadAsync(SlotFolder + path, temp, MaxFileBytes, ct);
            return Sha1Hex(temp);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    internal sealed record ManifestEntry(string Sha1, long Size, long UpdatedAtMs, string ETag)
    {
        public bool Matches(WebDavResource resource)
        {
            if (Sha1.Length == 0) return false;
            if (Size >= 0 && resource.Size >= 0 && Size != resource.Size) return false;
            if (ETag.Length > 0 && resource.ETag.Length > 0) return ETag == resource.ETag;
            long modified = resource.Modified?.ToUnixTimeMilliseconds() ?? 0;
            return UpdatedAtMs <= 0 || modified <= 0 || UpdatedAtMs == modified;
        }
    }

    private async Task<Dictionary<string, ManifestEntry>> ReadManifestAsync(CancellationToken ct)
    {
        var map = new Dictionary<string, ManifestEntry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            byte[]? bytes = await client.ReadBytesAsync(ManifestPath, 8 * 1024 * 1024, ct);
            if (bytes != null) return ParseManifest(bytes);
        }
        catch (WebDavException ex) when (ex.Status != System.Net.HttpStatusCode.Unauthorized)
        {
            // A missing or unreadable manifest only costs hashing.
        }
        return map;
    }

    internal static Dictionary<string, ManifestEntry> ParseManifest(byte[] bytes)
    {
        var map = new Dictionary<string, ManifestEntry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (JsonNode.Parse(bytes)?["entries"] is not JsonArray entries) return map;
            foreach (var entry in entries)
            {
                string local = CloudPaths.Normalize(entry?["local_relative_path"]?.GetValue<string>());
                if (!CloudPaths.IsSupported(local, includeSettings: true)) continue;
                map[local] = new ManifestEntry(
                    entry?["sha1"]?.GetValue<string>() ?? "",
                    entry?["size"]?.GetValue<long>() ?? -1,
                    entry?["updated_at_ms"]?.GetValue<long>() ?? 0,
                    entry?["etag"]?.GetValue<string>() ?? "");
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
        }
        return map;
    }

    private async Task WriteManifestAsync(CancellationToken ct)
    {
        var entries = new JsonArray();
        foreach (var file in _known.Values.OrderBy(f => f.LocalPath, StringComparer.OrdinalIgnoreCase))
        {
            _resources.TryGetValue(file.LocalPath, out var resource);
            entries.Add(new JsonObject
            {
                ["local_relative_path"] = file.LocalPath,
                ["remote_path"] = SlotFolder + file.LocalPath,
                ["size"] = file.Size,
                ["updated_at_ms"] = resource?.Modified?.ToUnixTimeMilliseconds() ?? 0,
                ["etag"] = resource?.ETag ?? "",
                ["sha1"] = file.Sha1,
            });
        }
        var root = new JsonObject
        {
            ["schema"] = 1,
            ["provider"] = "webdav",
            ["profile_id"] = Slot,
            ["remote_slot"] = Slot,
            ["written_at_ms"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ["entries"] = entries,
        };
        await client.UploadAsync(ManifestPath, System.Text.Encoding.UTF8.GetBytes(root.ToJsonString(new JsonSerializerOptions { WriteIndented = true })), ct);
    }

    private static bool SameVersion(WebDavResource a, WebDavResource b) =>
        a.Size == b.Size && (a.ETag.Length > 0 && b.ETag.Length > 0 ? a.ETag == b.ETag : a.Modified == b.Modified);

    private static string Sha1Hex(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA1.HashData(stream));
    }
}
