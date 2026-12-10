using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Sts2Launcher.Core.IO;
using Sts2Launcher.Core.Mods;
using Sts2Launcher.Core.State;
using Sts2Launcher.Core.Steam;

namespace Sts2Launcher.Core.Nexus;

public sealed class NexusException(string message, HttpStatusCode? status = null) : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;

    /// <summary>Nexus wants a non-premium user to start the download on the website (nxm link).</summary>
    public bool NeedsWebsite => Status == HttpStatusCode.Forbidden;
}

public enum NexusSort
{
    Downloads,
    Endorsements,
    Updated,
    Newest,
}

public sealed record NexusMod(
    int ModId, string Name, string Summary, string Author, string Version, long Downloads, long Endorsements,
    DateTimeOffset? Updated, string PictureUrl, bool Adult)
{
    public string Url => $"https://www.nexusmods.com/{NexusClient.GameDomain}/mods/{ModId}";
    public string UpdatedText => Updated?.ToLocalTime().ToString("yyyy-MM-dd") ?? "";
}

public sealed record NexusFile(int FileId, string Name, string Version, string Category, long SizeBytes, DateTimeOffset Uploaded,
    string Description, bool Primary, string FileName)
{
    public string CategoryText => Category.ToUpperInvariant() switch
    {
        "MAIN" => "主文件",
        "OPTIONAL" => "可选",
        "UPDATE" => "更新",
        "MISCELLANEOUS" => "其他",
        "OLD_VERSION" => "旧版本",
        "ARCHIVED" => "已归档",
        _ => Category,
    };

    public string SizeText => SizeBytes <= 0 ? "" : GameDownloader.FormatSize((ulong)SizeBytes);
    public string UploadedText => Uploaded.ToLocalTime().ToString("yyyy-MM-dd");
}

public sealed record NexusPage(int Total, IReadOnlyList<NexusMod> Items);

public sealed record NexusUser(string Name, bool IsPremium);

/// <summary>An nxm:// link from the website's "Mod Manager Download" button.</summary>
public sealed record NxmLink(string GameDomain, int ModId, int FileId, string? Key, string? Expires)
{
    private static readonly Regex Pattern = new(@"^nxm://([^/]+)/mods/(\d+)/files/(\d+)/?(?:\?(.*))?$", RegexOptions.IgnoreCase);

    public static NxmLink? TryParse(string? text)
    {
        var match = Pattern.Match((text ?? "").Trim());
        if (!match.Success) return null;
        if (!int.TryParse(match.Groups[2].Value, out int mod) || !int.TryParse(match.Groups[3].Value, out int file)) return null;
        string? key = null, expires = null;
        foreach (string pair in match.Groups[4].Value.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            string name = eq < 0 ? pair : pair[..eq];
            string value = eq < 0 ? "" : Uri.UnescapeDataString(pair[(eq + 1)..]);
            if (name.Equals("key", StringComparison.OrdinalIgnoreCase)) key = value;
            else if (name.Equals("expires", StringComparison.OrdinalIgnoreCase)) expires = value;
        }
        return new NxmLink(match.Groups[1].Value.ToLowerInvariant(), mod, file, key, expires);
    }
}

/// <summary>
/// NexusMods: browsing and file lists use the public GraphQL API (no key needed);
/// download links need the user's personal API key, and for non-premium accounts an nxm link from the website.
/// </summary>
public sealed class NexusClient(string? apiKey, LauncherPaths paths, ModLibrary library, ModSourceStore sources)
{
    public const string GameDomain = "slaythespire2";
    public const int PageSize = 30;
    private const string GraphQl = "https://api.nexusmods.com/v2/graphql";
    private const string V1 = "https://api.nexusmods.com/v1";
    private static readonly Regex ModUrl = new(@"nexusmods\.com/([^/]+)/mods/(\d+)", RegexOptions.IgnoreCase);

    private int? _gameId;

    public bool HasKey => !string.IsNullOrWhiteSpace(apiKey);

    public async Task<NexusUser> ValidateKeyAsync(CancellationToken ct)
    {
        var json = await V1GetAsync("/users/validate.json", ct);
        return new NexusUser(Str(json, "name") ?? "?", json?["is_premium"]?.GetValue<bool>() == true);
    }

    /// <summary>Searches by name, or opens one mod when given its ID or page URL.</summary>
    public async Task<NexusPage> SearchAsync(string text, NexusSort sort, int page, bool includeAdult, CancellationToken ct)
    {
        text = text.Trim();
        if (TryParseModId(text) is { } id)
        {
            var single = await GetModAsync(id, ct);
            return new NexusPage(single == null ? 0 : 1, single == null ? [] : [single]);
        }

        var filter = new JsonObject { ["gameDomainName"] = new JsonArray(new JsonObject { ["value"] = GameDomain }) };
        if (text.Length > 0) filter["nameStemmed"] = new JsonArray(new JsonObject { ["value"] = text, ["op"] = "MATCHES" });
        if (!includeAdult) filter["adultContent"] = new JsonArray(new JsonObject { ["value"] = false });
        string sortKey = sort switch
        {
            NexusSort.Endorsements => "endorsements",
            NexusSort.Updated => "updatedAt",
            NexusSort.Newest => "createdAt",
            _ => "downloads",
        };
        var variables = new JsonObject
        {
            ["filter"] = filter,
            ["sort"] = new JsonArray(new JsonObject { [sortKey] = new JsonObject { ["direction"] = "DESC" } }),
            ["offset"] = Math.Max(0, page - 1) * PageSize,
            ["count"] = PageSize,
        };
        const string query = """
            query($filter: ModsFilter, $sort: [ModsSort!], $offset: Int, $count: Int) {
              mods(filter: $filter, sort: $sort, offset: $offset, count: $count) {
                totalCount
                nodes { modId name summary author version downloads endorsements updatedAt pictureUrl adultContent }
              }
            }
            """;
        var data = await GraphQlAsync(query, variables, ct);
        var mods = data?["mods"];
        var nodes = mods?["nodes"]?.AsArray() ?? [];
        return new NexusPage(mods?["totalCount"]?.GetValue<int>() ?? 0, nodes.Select(ParseMod).OfType<NexusMod>().ToList());
    }

    public async Task<NexusMod?> GetModAsync(int modId, CancellationToken ct)
    {
        const string query = """
            query($ids: [CompositeDomainWithIdInput!]!) {
              legacyModsByDomain(ids: $ids) {
                nodes { modId name summary author version downloads endorsements updatedAt pictureUrl adultContent }
              }
            }
            """;
        var variables = new JsonObject
        {
            ["ids"] = new JsonArray(new JsonObject { ["gameDomain"] = GameDomain, ["modId"] = modId }),
        };
        var data = await GraphQlAsync(query, variables, ct);
        return data?["legacyModsByDomain"]?["nodes"]?.AsArray().Select(ParseMod).OfType<NexusMod>().FirstOrDefault();
    }

    public async Task<IReadOnlyList<NexusFile>> GetFilesAsync(int modId, CancellationToken ct)
    {
        int gameId = await GameIdAsync(ct);
        const string query = """
            query($modId: ID!, $gameId: ID!) {
              modFiles(modId: $modId, gameId: $gameId) { fileId name version category sizeInBytes size date description primary uri }
            }
            """;
        var data = await GraphQlAsync(query, new JsonObject { ["modId"] = modId, ["gameId"] = gameId }, ct);
        var files = data?["modFiles"]?.AsArray() ?? [];
        return files.Select(ParseFile).OfType<NexusFile>()
            .Where(f => !f.Category.Equals("ARCHIVED", StringComparison.OrdinalIgnoreCase)
                && !f.Category.Equals("DELETED", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => CategoryOrder(f.Category)).ThenByDescending(f => f.Uploaded)
            .ToList();
    }

    /// <summary>
    /// Downloads a file and imports its MODs. Premium accounts can download directly; others need
    /// <paramref name="key"/>/<paramref name="expires"/> from an nxm link.
    /// </summary>
    public async Task<ModImportResult> InstallAsync(
        NexusMod mod, NexusFile file, string? key, string? expires, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        string path = $"/games/{GameDomain}/mods/{mod.ModId}/files/{file.FileId}/download_link.json";
        if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(expires))
        {
            path += $"?key={Uri.EscapeDataString(key)}&expires={Uri.EscapeDataString(expires)}";
        }
        progress?.Report(new DownloadProgress("正在获取下载地址…", 0, 0, 0, 0));
        var links = (await V1GetAsync(path, ct))?.AsArray() ?? [];
        string? url = links.Select(l => Str(l, "URI")).FirstOrDefault(u => !string.IsNullOrEmpty(u));
        if (url == null) throw new NexusException("NexusMods 没有返回下载地址。");

        string staging = paths.NewStagingDirectory();
        try
        {
            string name = WorkshopClient.SafeFileName(file.FileName.Length > 0 ? file.FileName : Uri.UnescapeDataString(new Uri(url).AbsolutePath),
                $"nexus-{mod.ModId}-{file.FileId}.zip");
            string archive = Path.Combine(staging, name);
            await HttpDownload.ToFileAsync(url, null, archive, progress, ct);

            progress?.Report(new DownloadProgress("正在导入 MOD…", 0, 0, 0, 0));
            var result = await Task.Run(() => library.Import(archive, replaceExisting: true, ct), ct);
            if (result.Imported.Count == 0) throw new ModImportException("下载的文件里没有找到 MOD（缺少 MOD 清单文件）。");
            sources.Set(result.Imported.Select(m => m.Id), new ModSource(
                ModSourceKind.Nexus, mod.ModId.ToString(CultureInfo.InvariantCulture), file.FileId.ToString(CultureInfo.InvariantCulture),
                mod.Name, file.Uploaded.ToUnixTimeSeconds(), file.Version, DateTimeOffset.Now));
            return result;
        }
        finally
        {
            FileUtil.DeleteDirectory(staging);
        }
    }

    /// <summary>Installed Nexus MODs whose mod has a main file newer than the one installed.</summary>
    public async Task<IReadOnlyList<(ModUpdate Update, NexusMod? Mod, NexusFile File)>> CheckUpdatesAsync(CancellationToken ct)
    {
        var result = new List<(ModUpdate, NexusMod?, NexusFile)>();
        foreach (var group in sources.All().Where(kv => kv.Value.Kind == ModSourceKind.Nexus).GroupBy(kv => kv.Value.ItemId))
        {
            if (!int.TryParse(group.Key, out int modId)) continue;
            var files = await GetFilesAsync(modId, ct);
            var newest = files.Where(f => f.Category.Equals("MAIN", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.Uploaded).FirstOrDefault();
            if (newest == null) continue;
            foreach (var (installedId, source) in group)
            {
                if (newest.Uploaded.ToUnixTimeSeconds() > source.UpdatedAt
                    && newest.FileId.ToString(CultureInfo.InvariantCulture) != source.FileId)
                {
                    result.Add((new ModUpdate(installedId, source, newest.Uploaded.ToUnixTimeSeconds(), newest.Version,
                        newest.FileId.ToString(CultureInfo.InvariantCulture)), null, newest));
                }
            }
        }
        return result;
    }

    public static int? TryParseModId(string text)
    {
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int id) && id > 0) return id;
        var match = ModUrl.Match(text);
        if (match.Success && match.Groups[1].Value.Equals(GameDomain, StringComparison.OrdinalIgnoreCase)
            && int.TryParse(match.Groups[2].Value, out id))
        {
            return id;
        }
        return null;
    }

    internal static NexusMod? ParseMod(JsonNode? node)
    {
        if (node?["modId"]?.GetValue<int>() is not { } id) return null;
        return new NexusMod(id, Str(node, "name") ?? $"MOD {id}", Str(node, "summary") ?? "", Str(node, "author") ?? "",
            Str(node, "version") ?? "", Long(node["downloads"]), Long(node["endorsements"]),
            DateTimeOffset.TryParse(Str(node, "updatedAt"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null,
            Str(node, "pictureUrl") ?? "", node["adultContent"]?.GetValue<bool>() == true);
    }

    internal static NexusFile? ParseFile(JsonNode? node)
    {
        if (node == null) return null;
        int id = (int)Long(node["fileId"]);
        if (id <= 0) return null;
        long size = Long(node["sizeInBytes"]);
        if (size <= 0) size = Long(node["size"]) * 1024;
        return new NexusFile(id, Str(node, "name") ?? $"文件 {id}", Str(node, "version") ?? "", Str(node, "category") ?? "",
            size, DateTimeOffset.FromUnixTimeSeconds(Long(node["date"])), Str(node, "description") ?? "",
            Long(node["primary"]) != 0, Str(node, "uri") ?? "");
    }

    private static int CategoryOrder(string category) => category.ToUpperInvariant() switch
    {
        "MAIN" => 0,
        "UPDATE" => 1,
        "OPTIONAL" => 2,
        "MISCELLANEOUS" => 3,
        _ => 4,
    };

    private async Task<int> GameIdAsync(CancellationToken ct)
    {
        if (_gameId is { } known) return known;
        var data = await GraphQlAsync("query($d: String!) { game(domainName: $d) { id } }", new JsonObject { ["d"] = GameDomain }, ct);
        _gameId = (int)Long(data?["game"]?["id"]);
        if (_gameId <= 0) throw new NexusException("NexusMods 上找不到这个游戏。");
        return _gameId.Value;
    }

    private async Task<JsonNode?> GraphQlAsync(string query, JsonObject variables, CancellationToken ct)
    {
        var body = new JsonObject { ["query"] = query, ["variables"] = variables };
        using var request = new HttpRequestMessage(HttpMethod.Post, GraphQl)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        AddHeaders(request, authenticated: false);
        var root = await SendAsync(request, ct);
        if (root?["errors"] is JsonArray { Count: > 0 } errors)
        {
            throw new NexusException("NexusMods 返回错误：" + (Str(errors[0], "message") ?? errors.ToJsonString()));
        }
        return root?["data"];
    }

    private async Task<JsonNode?> V1GetAsync(string path, CancellationToken ct)
    {
        if (!HasKey) throw new NexusException("需要先填写 NexusMods API 密钥。");
        using var request = new HttpRequestMessage(HttpMethod.Get, V1 + path);
        AddHeaders(request, authenticated: true);
        return await SendAsync(request, ct);
    }

    private void AddHeaders(HttpRequestMessage request, bool authenticated)
    {
        string version = typeof(NexusClient).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        request.Headers.TryAddWithoutValidation("Application-Name", "Sts2WindowsLauncher");
        request.Headers.TryAddWithoutValidation("Application-Version", version);
        if (authenticated) request.Headers.TryAddWithoutValidation("apikey", apiKey!.Trim());
    }

    private static async Task<JsonNode?> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var response = await HttpDownload.Client.SendAsync(request, ct);
        string text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            string detail = "";
            try { detail = Str(JsonNode.Parse(text), "message") ?? ""; } catch (JsonException) { }
            throw new NexusException(response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => "NexusMods API 密钥无效，请重新填写。",
                HttpStatusCode.Forbidden => "NexusMods 不允许直接下载：非高级会员需要先在网页上点“Mod Manager Download”，启动器会接收 nxm 链接。"
                    + (detail.Length > 0 ? $"\n（{detail}）" : ""),
                HttpStatusCode.TooManyRequests => "NexusMods 请求次数超过限制，请稍后再试。",
                _ => $"NexusMods 请求失败：HTTP {(int)response.StatusCode} {detail}",
            }, response.StatusCode);
        }
        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            throw new NexusException("NexusMods 返回的数据无法解析。");
        }
    }

    private static string? Str(JsonNode? node, string name) =>
        node?[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static long Long(JsonNode? node)
    {
        if (node is not JsonValue v) return 0;
        if (v.TryGetValue<long>(out long l)) return l;
        if (v.TryGetValue<int>(out int i)) return i;
        if (v.TryGetValue<double>(out double d)) return (long)d;
        return v.TryGetValue<string>(out var s) && long.TryParse(s, out l) ? l : 0;
    }
}
