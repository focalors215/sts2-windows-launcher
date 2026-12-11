using SteamKit2;
using SteamKit2.Internal;
using Sts2Launcher.Core.IO;
using Sts2Launcher.Core.Mods;
using Sts2Launcher.Core.State;

namespace Sts2Launcher.Core.Steam;

public enum WorkshopSort
{
    /// <summary>Most popular in the last week (Steam's default).</summary>
    Trending,
    MostSubscribed,
    TopRated,
    Newest,
    RecentlyUpdated,
}

public sealed record WorkshopItem(
    ulong Id, string Title, string Description, string PreviewUrl, DateTimeOffset Updated, DateTimeOffset Created,
    ulong FileSize, uint Subscriptions, uint VotesUp, uint VotesDown, IReadOnlyList<string> Tags,
    ulong ManifestId, string FileUrl, string FileName, bool Banned)
{
    public string Url => $"https://steamcommunity.com/sharedfiles/filedetails/?id={Id}";
    public string SizeText => FileSize == 0 ? "" : GameDownloader.FormatSize(FileSize);
    public string TagsText => string.Join("、", Tags);
    public string UpdatedText => Updated.ToLocalTime().ToString("yyyy-MM-dd");
}

/// <summary>One page of results. <paramref name="TotalIsEstimate"/>: the source only said whether a next page exists.</summary>
public sealed record WorkshopPage(uint Total, IReadOnlyList<WorkshopItem> Items, bool TotalIsEstimate = false);

/// <summary>An installed MOD whose Workshop or Nexus source has a newer version.</summary>
public sealed record ModUpdate(string ModId, ModSource Source, long NewUpdatedAt, string? NewVersion, string? NewFileId);

/// <summary>Browses and installs Steam Workshop items for the game, through the signed-in Steam connection.</summary>
public sealed class WorkshopClient(SteamSession session, LauncherPaths paths, ModLibrary library, ModSourceStore sources)
{
    public const int PageSize = 30;
    private const int SimplifiedChinese = 6;
    private uint? _workshopDepot;

    private PublishedFile Service => session.Unified.CreateService<PublishedFile>();
    private static uint AppId => GameConstants.SteamAppId;

    public async Task<WorkshopPage> QueryAsync(string search, WorkshopSort sort, int page, CancellationToken ct)
    {
        session.EnsureLoggedOn();
        search = search.Trim();
        var request = new CPublishedFile_QueryFiles_Request
        {
            appid = AppId,
            page = (uint)Math.Max(1, page),
            numperpage = PageSize,
            query_type = QueryType(sort, search.Length > 0),
            days = sort == WorkshopSort.Trending ? 7u : 0u,
            search_text = search,
            language = SimplifiedChinese,
            return_details = true,
            return_previews = true,
            return_short_description = true,
            return_tags = true,
            return_vote_data = true,
            strip_description_bbcode = true,
        };
        var response = await Service.QueryFiles(request).ToTask().WaitAsync(ct);
        Ensure(response.Result, "查询创意工坊");
        return new WorkshopPage(response.Body.total, response.Body.publishedfiledetails.Select(ToItem).ToList());
    }

    public async Task<WorkshopPage> SubscriptionsAsync(int page, CancellationToken ct)
    {
        session.EnsureLoggedOn();
        var request = new CPublishedFile_GetUserFiles_Request
        {
            steamid = session.SteamId!.ConvertToUInt64(),
            appid = AppId,
            type = "mysubscriptions",
            page = (uint)Math.Max(1, page),
            numperpage = PageSize,
            sortmethod = "subscriptiondate",
            language = SimplifiedChinese,
            return_short_description = true,
            return_previews = true,
            return_tags = true,
            strip_description_bbcode = true,
        };
        var response = await Service.GetUserFiles(request).ToTask().WaitAsync(ct);
        Ensure(response.Result, "读取订阅");
        return new WorkshopPage(response.Body.total, response.Body.publishedfiledetails.Select(ToItem).ToList());
    }

    public async Task<IReadOnlyList<WorkshopItem>> DetailsAsync(IEnumerable<ulong> ids, CancellationToken ct)
    {
        session.EnsureLoggedOn();
        var list = ids.Distinct().ToList();
        var items = new List<WorkshopItem>();
        foreach (var chunk in list.Chunk(50))
        {
            var request = new CPublishedFile_GetDetails_Request
            {
                appid = AppId,
                language = SimplifiedChinese,
                includetags = true,
                short_description = true,
                strip_description_bbcode = true,
            };
            request.publishedfileids.AddRange(chunk);
            var response = await Service.GetDetails(request).ToTask().WaitAsync(ct);
            Ensure(response.Result, "读取创意工坊物品");
            items.AddRange(response.Body.publishedfiledetails.Where(d => d.result == (uint)EResult.OK).Select(ToItem));
        }
        return items;
    }

    public async Task SetSubscribedAsync(ulong id, bool subscribed, CancellationToken ct)
    {
        session.EnsureLoggedOn();
        EResult result;
        if (subscribed)
        {
            var response = await Service.Subscribe(new CPublishedFile_Subscribe_Request
            {
                publishedfileid = id, appid = (int)AppId, list_type = 1, notify_client = true,
            }).ToTask().WaitAsync(ct);
            result = response.Result;
        }
        else
        {
            var response = await Service.Unsubscribe(new CPublishedFile_Unsubscribe_Request
            {
                publishedfileid = id, appid = (int)AppId, list_type = 1, notify_client = true,
            }).ToTask().WaitAsync(ct);
            result = response.Result;
        }
        Ensure(result, subscribed ? "订阅" : "取消订阅");
    }

    /// <summary>Downloads the item's current content and imports every MOD in it into the library, replacing older copies.</summary>
    public async Task<ModImportResult> InstallAsync(WorkshopItem item, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        session.EnsureLoggedOn();
        if (item.Banned) throw new SteamDownloadException("这个物品已被 Steam 封禁，不能下载。");
        string staging = paths.NewStagingDirectory();
        try
        {
            string content;
            if (item.FileUrl.Length > 0)
            {
                content = Path.Combine(staging, SafeFileName(item.FileName, $"workshop-{item.Id}.zip"));
                await HttpDownload.ToFileAsync(item.FileUrl, null, content, progress, ct);
            }
            else if (item.ManifestId != 0)
            {
                content = Path.Combine(staging, "content");
                var downloader = new GameDownloader(session, paths);
                _workshopDepot ??= (await downloader.GetAppInfoAsync(ct)).WorkshopDepotId;
                await downloader.FetchDepotAsync(AppId, _workshopDepot.Value, item.ManifestId, "public", content, progress, ct);
            }
            else
            {
                throw new SteamDownloadException("这个物品没有可下载的内容。");
            }

            progress?.Report(new DownloadProgress("正在导入 MOD…", 0, 0, 0, 0));
            var result = await Task.Run(() => library.Import(content, replaceExisting: true, ct), ct);
            if (result.Imported.Count == 0)
            {
                throw new ModImportException("下载的内容里没有找到 MOD（缺少 MOD 清单文件）。");
            }
            sources.Set(result.Imported.Select(m => m.Id), new ModSource(
                ModSourceKind.Workshop, item.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), null,
                item.Title, item.Updated.ToUnixTimeSeconds(), null, DateTimeOffset.Now));
            return result;
        }
        finally
        {
            FileUtil.DeleteDirectory(staging);
        }
    }

    /// <summary>Installed MODs from the Workshop whose item was updated after we installed it.</summary>
    public async Task<IReadOnlyList<(ModUpdate Update, WorkshopItem Item)>> CheckUpdatesAsync(CancellationToken ct)
    {
        var installed = sources.All()
            .Where(kv => kv.Value.Kind == ModSourceKind.Workshop && ulong.TryParse(kv.Value.ItemId, out _))
            .ToList();
        if (installed.Count == 0) return [];
        var items = (await DetailsAsync(installed.Select(kv => ulong.Parse(kv.Value.ItemId)), ct)).ToDictionary(i => i.Id);
        var result = new List<(ModUpdate, WorkshopItem)>();
        foreach (var (modId, source) in installed)
        {
            if (items.TryGetValue(ulong.Parse(source.ItemId), out var item) && item.Updated.ToUnixTimeSeconds() > source.UpdatedAt)
            {
                result.Add((new ModUpdate(modId, source, item.Updated.ToUnixTimeSeconds(), null, null), item));
            }
        }
        return result;
    }

    internal static uint QueryType(WorkshopSort sort, bool hasSearch) => sort switch
    {
        // EPublishedFileQueryType values.
        WorkshopSort.Trending => hasSearch ? 12u : 3u,
        WorkshopSort.MostSubscribed => 9u,
        WorkshopSort.TopRated => 0u,
        WorkshopSort.Newest => 1u,
        _ => 21u,
    };

    internal static WorkshopItem ToItem(PublishedFileDetails d) => new(
        d.publishedfileid,
        string.IsNullOrWhiteSpace(d.title) ? $"物品 {d.publishedfileid}" : d.title,
        string.IsNullOrWhiteSpace(d.short_description) ? d.file_description ?? "" : d.short_description,
        d.preview_url ?? "",
        DateTimeOffset.FromUnixTimeSeconds(d.time_updated),
        DateTimeOffset.FromUnixTimeSeconds(d.time_created),
        d.file_size,
        d.subscriptions,
        d.vote_data?.votes_up ?? 0,
        d.vote_data?.votes_down ?? 0,
        d.tags.Select(t => string.IsNullOrEmpty(t.display_name) ? t.tag : t.display_name).Where(t => !string.IsNullOrEmpty(t)).ToList(),
        d.hcontent_file,
        d.file_url ?? "",
        d.filename ?? "",
        d.banned);

    internal static string SafeFileName(string? name, string fallback)
    {
        string file = Path.GetFileName((name ?? "").Replace('\\', '/').Split('/').Last());
        return FileUtil.IsSafeName(file) ? file : fallback;
    }

    private static void Ensure(EResult result, string what)
    {
        if (result != EResult.OK) throw new SteamDownloadException($"{what}失败：{result}");
    }
}
