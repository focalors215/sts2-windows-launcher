using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sts2Launcher.Core.IO;
using SteamKit2;
using SteamKit2.CDN;

namespace Sts2Launcher.Core.Steam;

/// <summary>A downloadable version the station offers for a Workshop item.</summary>
public sealed record SupplyStationBranch(string Branch, ulong? ManifestId, DateTimeOffset? PublishedAt, bool Verified)
{
    public string Label => Verified
        ? $"{Branch}（{PublishedAt?.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "快照"}）"
        : $"{Branch}（站点默认内容）";
}

/// <summary>What the station handed out, kept for the MOD source record (never keys, request codes or tokens).</summary>
public sealed record SupplyStationResult(string Title, string ContentVersion, string Branch);

/// <summary>
/// Client for apricityx's "Spire Supply Station" (尖塔补给站), the third-party service the Android launcher uses to
/// download public Workshop MODs without a Steam account. The station hands out a download descriptor with temporary
/// CDN authorisation; content still comes from Steam's CDN (or an HTTPS direct link) and is verified against the
/// manifest hashes. No Steam credentials are ever sent to the station. Same protocol as the Android launcher's
/// SpireSupplyStationClient.
/// </summary>
public sealed class SupplyStationClient
{
    public const string BaseUrl = "https://workshop.apricityx.top";
    public const string SourceName = "spire_supply_station";
    public const string DefaultBranch = "public";
    private const int MaxJsonBytes = 1024 * 1024;
    private const int MaxAttempts = 6;
    private static readonly string[] FallbackBranches = ["public", "public-beta"];
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString };

    private readonly HttpClient _api;
    private readonly SteamClient _steamClient;
    private readonly Func<string, string, IProgress<DownloadProgress>?, CancellationToken, Task> _directDownload;

    public SupplyStationClient(SteamClient steamClient, HttpMessageHandler? handler = null,
        Func<string, string, IProgress<DownloadProgress>?, CancellationToken, Task>? directDownload = null)
    {
        _steamClient = steamClient;
        _api = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false }, disposeHandler: handler == null)
        {
            Timeout = TimeSpan.FromSeconds(30),
        };
        _directDownload = directDownload ?? ((url, file, progress, ct) => HttpDownload.ToFileAsync(url, null, file, progress, ct));
    }

    /// <summary>Versions the station can serve for this item, newest game branch first as the station lists them.</summary>
    public async Task<IReadOnlyList<SupplyStationBranch>> BranchesAsync(ulong publishedFileId, CancellationToken ct)
    {
        var versions = await GetAsync<BranchVersions>(ItemUrl("/api/workshop/versions", publishedFileId), ct);
        if (!versions.Enabled) return FallbackBranches.Select(b => new SupplyStationBranch(b, null, null, false)).ToList();
        return (versions.Choices ?? [])
            .Where(c => c.Status == "MATCH" && !string.IsNullOrWhiteSpace(c.GameBranch) && c.GameBranch != "supply-station-default")
            .Select(c => new SupplyStationBranch(
                c.GameBranch,
                ulong.TryParse(c.ManifestId, NumberStyles.None, CultureInfo.InvariantCulture, out ulong m) ? m : null,
                DateTimeOffset.TryParse(c.PublishedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null,
                true))
            .ToList();
    }

    /// <summary>
    /// Downloads the item into <paramref name="directory"/> (a depot's files, or one archive for direct links) and
    /// returns what was downloaded. <paramref name="branch"/> is the game branch to match ("public" by default).
    /// </summary>
    public async Task<SupplyStationResult> DownloadAsync(
        ulong publishedFileId, SupplyStationBranch? branch, string directory, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        string gameBranch = branch?.Branch ?? DefaultBranch;
        progress?.Report(new DownloadProgress("正在向尖塔补给站请求下载信息…", 0, 0, 0, 0));
        var descriptor = await LoadDescriptorAsync(publishedFileId, gameBranch, refresh: false, versionId: null, ct);
        if (!descriptor.IsValid) descriptor = await LoadDescriptorAsync(publishedFileId, gameBranch, true, descriptor.VersionId, ct);
        if (!descriptor.IsValid) throw new SteamDownloadException("尖塔补给站的下载授权已过期。");
        if (branch?.ManifestId is { } wanted && descriptor.ManifestNumber != wanted)
        {
            throw new SteamDownloadException("尖塔补给站上的版本变了，请重新选择分支。");
        }
        Directory.CreateDirectory(directory);

        switch (descriptor.Mode)
        {
            case "DIRECT":
                if (!Uri.TryCreate(descriptor.DirectUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps || url.UserInfo.Length > 0)
                {
                    throw new SteamDownloadException("尖塔补给站给出的下载地址不安全。");
                }
                string file = Path.Combine(directory, WorkshopClient.SafeFileName(descriptor.FileName, $"workshop-{publishedFileId}.zip"));
                await _directDownload(url.AbsoluteUri, file, progress, ct);
                break;
            case "UGC":
                await new UgcDownload(this, publishedFileId, gameBranch, descriptor).RunAsync(directory, progress, ct);
                break;
            default:
                throw new SteamDownloadException("尖塔补给站返回了不支持的下载方式：" + descriptor.Mode);
        }
        return new SupplyStationResult(descriptor.Title, descriptor.ContentVersion, gameBranch);
    }

    private async Task<Descriptor> LoadDescriptorAsync(ulong publishedFileId, string branch, bool refresh, string? versionId, CancellationToken ct)
    {
        var descriptor = await GetAsync<Descriptor>(BrowserUrl("descriptor", publishedFileId, branch, versionId, refresh ? [("refresh", "true")] : []), ct);
        if (descriptor.AppId != GameConstants.SteamAppId || descriptor.PublishedFileId != publishedFileId.ToString(CultureInfo.InvariantCulture))
        {
            throw new SteamDownloadException("尖塔补给站返回了另一个创意工坊物品。");
        }
        if (descriptor.GameBranch != branch) throw new SteamDownloadException("尖塔补给站没有这个分支的内容。");
        foreach (var endpoint in descriptor.Endpoints ?? []) CheckedOrigin(endpoint.Origin);
        return descriptor;
    }

    private static string ItemUrl(string path, ulong publishedFileId) =>
        $"{BaseUrl}{path}?appId={GameConstants.SteamAppId}&publishedFileId={publishedFileId}";

    private static string BrowserUrl(string path, ulong publishedFileId, string branch, string? versionId, (string Name, string Value)[] extra)
    {
        string url = ItemUrl("/api/downloads/browser/" + path, publishedFileId) + "&gameBranch=" + Uri.EscapeDataString(branch);
        if (versionId != null) url += "&versionId=" + Uri.EscapeDataString(versionId);
        foreach (var (name, value) in extra) url += "&" + name + "=" + Uri.EscapeDataString(value);
        return url;
    }

    private async Task<T> GetAsync<T>(string url, CancellationToken ct)
    {
        string text;
        try
        {
            using var response = await _api.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new SteamDownloadException($"尖塔补给站请求失败（HTTP {(int)response.StatusCode}）。");
            }
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            byte[] chunk = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + read > MaxJsonBytes) throw new SteamDownloadException("尖塔补给站的响应太大。");
                buffer.Write(chunk, 0, read);
            }
            text = System.Text.Encoding.UTF8.GetString(buffer.ToArray());
        }
        catch (HttpRequestException ex)
        {
            throw new SteamDownloadException("连不上尖塔补给站：" + ex.Message, ex);
        }
        try
        {
            return JsonSerializer.Deserialize<T>(text, Json) ?? throw new SteamDownloadException("尖塔补给站的响应是空的。");
        }
        catch (JsonException ex)
        {
            throw new SteamDownloadException("尖塔补给站的响应格式不对。", ex);
        }
    }

    /// <summary>A CDN origin must be a bare scheme://host with the default port; plain HTTP origins are upgraded to HTTPS.</summary>
    internal static string CheckedOrigin(string origin)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || !uri.IsDefaultPort || uri.UserInfo.Length > 0 || uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            throw new SteamDownloadException("尖塔补给站给出的 CDN 地址无效：" + origin);
        }
        return uri.Host;
    }

    /// <summary>One UGC download: the manifest and chunks come from the station's CDN hosts with its tokens.</summary>
    private sealed class UgcDownload(SupplyStationClient station, ulong fileId, string branch, Descriptor first)
    {
        private readonly Descriptor original = first;
        private readonly SemaphoreSlim _refreshLock = new(1, 1);
        private readonly ConcurrentDictionary<string, string> _tokens = new(StringComparer.OrdinalIgnoreCase);
        private readonly Client _cdn = new(station._steamClient);
        private Descriptor _current = first;
        private int _serverIndex;

        public async Task RunAsync(string directory, IProgress<DownloadProgress>? progress, CancellationToken ct)
        {
            if (original.Endpoints is not { Count: > 0 } endpoints) throw new SteamDownloadException("尖塔补给站没有给出下载服务器。");
            if (original.DepotId is not { } depotId || original.ManifestNumber is not { } manifestId)
            {
                throw new SteamDownloadException("尖塔补给站返回的清单信息不完整。");
            }
            byte[] depotKey;
            try
            {
                depotKey = Convert.FromBase64String(original.DepotKeyBase64 ?? "");
            }
            catch (FormatException)
            {
                depotKey = [];
            }
            if (depotKey.Length != 32) throw new SteamDownloadException("尖塔补给站返回的解密密钥无效。");
            if (!ulong.TryParse(original.RequestCode, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                throw new SteamDownloadException("尖塔补给站返回的清单访问码无效。");
            }
            var servers = endpoints
                .Select(e => (Server)new DnsEndPoint(CheckedOrigin(e.Origin), 443))
                .ToList();

            progress?.Report(new DownloadProgress("正在下载文件清单…", 0, 0, 0, 0));
            var manifest = await WithRetries(servers, true, async (server, token) =>
            {
                var descriptor = _current;
                ulong requestCode = ulong.Parse(descriptor.RequestCode!, CultureInfo.InvariantCulture);
                return await _cdn.DownloadManifestAsync(depotId, manifestId, requestCode, server, depotKey, null, token);
            }, ct);

            await GameDownloader.WriteManifestAsync(manifest, directory,
                (chunk, buffer, token) => WithRetries(servers, false,
                    (server, t) => _cdn.DownloadDepotChunkAsync(depotId, chunk, server, buffer, depotKey, null, t), token),
                progress, ct);
        }

        private async Task<T> WithRetries<T>(List<Server> servers, bool isManifest, Func<Server, string?, Task<T>> call, CancellationToken ct)
        {
            Exception? last = null;
            for (int attempt = 0; attempt < MaxAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                var server = servers[(int)((uint)Volatile.Read(ref _serverIndex) % (uint)servers.Count)];
                try
                {
                    var descriptor = await FreshDescriptorAsync(ct);
                    return await call(server, TokenFor(server.Host!, descriptor)).WaitAsync(ct);
                }
                catch (SteamKitWebRequestException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    last = ex;
                    if (isManifest) await RefreshDescriptorAsync(_current, ct);
                    else await RefreshTokenAsync(server.Host!, ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested && ex is not SteamDownloadException)
                {
                    last = ex;
                    Interlocked.Increment(ref _serverIndex);
                    await Task.Delay(TimeSpan.FromMilliseconds(250 * (attempt + 1)), ct);
                }
            }
            throw new SteamDownloadException((isManifest ? "下载文件清单失败：" : "下载数据块失败：") + last?.Message, last);
        }

        private string? TokenFor(string host, Descriptor descriptor)
        {
            if (_tokens.TryGetValue(host, out string? token)) return token;
            var endpoint = (descriptor.Endpoints ?? []).FirstOrDefault(e => CheckedOrigin(e.Origin).Equals(host, StringComparison.OrdinalIgnoreCase))
                ?? throw new SteamDownloadException("尖塔补给站已不再授权这个 CDN 服务器。");
            return endpoint.Query?.TrimStart('?');
        }

        private async Task RefreshTokenAsync(string host, CancellationToken ct)
        {
            var response = await station.GetAsync<TokenResponse>(
                BrowserUrl("cdn/token", fileId, branch, original.VersionId, [("host", host), ("refresh", "true")]), ct);
            if (!CheckedOrigin(response.Origin).Equals(host, StringComparison.OrdinalIgnoreCase))
            {
                throw new SteamDownloadException("尖塔补给站返回的 CDN 授权和服务器不匹配。");
            }
            string query = response.Query.Trim().TrimStart('?');
            if (query.Length == 0 || query.Contains('\r') || query.Contains('\n')) throw new SteamDownloadException("尖塔补给站返回的 CDN 授权无效。");
            _tokens[host] = query;
        }

        private async Task<Descriptor> FreshDescriptorAsync(CancellationToken ct)
        {
            var descriptor = Volatile.Read(ref _current);
            return descriptor.IsValid ? descriptor : await RefreshDescriptorAsync(descriptor, ct);
        }

        private async Task<Descriptor> RefreshDescriptorAsync(Descriptor observed, CancellationToken ct)
        {
            await _refreshLock.WaitAsync(ct);
            try
            {
                if (!ReferenceEquals(_current, observed)) return _current;
                var replacement = await station.LoadDescriptorAsync(fileId, branch, true, original.VersionId, ct);
                if (replacement.Mode != original.Mode || replacement.ManifestId != original.ManifestId
                    || replacement.DepotId != original.DepotId || replacement.ContentVersion != original.ContentVersion
                    || replacement.VersionId != original.VersionId || replacement.DepotKeyBase64 != original.DepotKeyBase64)
                {
                    throw new SteamDownloadException("下载过程中尖塔补给站上的内容变了，请重新下载。");
                }
                if (!replacement.IsValid) throw new SteamDownloadException("尖塔补给站的下载授权已过期。");
                _tokens.Clear();
                Volatile.Write(ref _current, replacement);
                return replacement;
            }
            finally
            {
                _refreshLock.Release();
            }
        }
    }

    private sealed class BranchVersions
    {
        public bool Enabled { get; init; }
        public List<BranchChoice>? Choices { get; init; }
    }

    private sealed class BranchChoice
    {
        public string GameBranch { get; init; } = "";
        public string Status { get; init; } = "";
        public string? ManifestId { get; init; }
        public string? PublishedAt { get; init; }
    }

    internal sealed class Descriptor
    {
        public string Mode { get; init; } = "";
        public uint AppId { get; init; }
        public string PublishedFileId { get; init; } = "";
        public string Title { get; init; } = "";
        public string FileName { get; init; } = "";
        public string ContentVersion { get; init; } = "";
        public string? GameBranch { get; init; }
        public string? VersionId { get; init; }
        public string? DirectUrl { get; init; }
        public string? ManifestId { get; init; }
        public uint? DepotId { get; init; }
        public string? RequestCode { get; init; }
        public List<Endpoint>? Endpoints { get; init; }
        public string? DepotKeyBase64 { get; init; }
        public DateTimeOffset ExpiresAt { get; init; }

        [JsonIgnore] public bool IsValid => ExpiresAt > DateTimeOffset.UtcNow;
        [JsonIgnore] public ulong? ManifestNumber =>
            ulong.TryParse(ManifestId, NumberStyles.None, CultureInfo.InvariantCulture, out ulong m) ? m : null;
    }

    internal sealed class Endpoint
    {
        public string Origin { get; init; } = "";
        public string? Query { get; init; }
    }

    private sealed class TokenResponse
    {
        public string Origin { get; init; } = "";
        public string Query { get; init; } = "";
    }
}
