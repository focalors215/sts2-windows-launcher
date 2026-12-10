using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sts2Launcher.Core.IO;
using Sts2Launcher.Core.Mods;
using Sts2Launcher.Core.State;
using SteamKit2;

namespace Sts2Launcher.Core.Steam;

/// <summary>
/// Workshop features that work without a Steam login: item details through Steam's public Web API, and downloads
/// through the Spire Supply Station (<see cref="SupplyStationClient"/>).
/// </summary>
public sealed partial class AnonymousWorkshop(LauncherPaths paths, ModLibrary library, ModSourceStore sources, HttpMessageHandler? handler = null)
{
    public const string StationFilePrefix = "station:";
    private const string DetailsUrl = "https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/";

    private readonly HttpClient _http = new(handler ?? new HttpClientHandler(), disposeHandler: handler == null) { Timeout = TimeSpan.FromSeconds(30) };
    private SupplyStationClient? _station;

    internal SupplyStationClient Station => _station ??= new SupplyStationClient(new SteamClient(), handler);

    /// <summary>"3747509118", or a steamcommunity.com link with ?id=… → the item id.</summary>
    public static ulong? ParseItemId(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string t = text.Trim();
        if (ulong.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out ulong id) && id > 0) return id;
        var match = IdParameter().Match(t);
        return match.Success && ulong.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0 ? id : null;
    }

    [GeneratedRegex(@"[?&]id=(\d{1,20})")]
    private static partial Regex IdParameter();

    /// <summary>Public details of the given items (no login, no API key). Items Steam does not return are left out.</summary>
    public async Task<IReadOnlyList<WorkshopItem>> DetailsAsync(IEnumerable<ulong> ids, CancellationToken ct)
    {
        var result = new List<WorkshopItem>();
        foreach (var chunk in ids.Distinct().Chunk(50))
        {
            var form = new List<KeyValuePair<string, string>> { new("itemcount", chunk.Length.ToString(CultureInfo.InvariantCulture)) };
            for (int i = 0; i < chunk.Length; i++) form.Add(new($"publishedfileids[{i}]", chunk[i].ToString(CultureInfo.InvariantCulture)));
            using var response = await _http.PostAsync(DetailsUrl, new FormUrlEncodedContent(form), ct);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (!json.RootElement.TryGetProperty("response", out var body) || !body.TryGetProperty("publishedfiledetails", out var list)) continue;
            foreach (var d in list.EnumerateArray())
            {
                if (Int(d, "result") != 1 || Int(d, "consumer_app_id") is long app && app != GameConstants.SteamAppId) continue;
                ulong id = ULong(d, "publishedfileid");
                string title = Str(d, "title");
                result.Add(new WorkshopItem(
                    id, title.Length == 0 ? $"物品 {id}" : title, Str(d, "description"), Str(d, "preview_url"),
                    DateTimeOffset.FromUnixTimeSeconds(Int(d, "time_updated") ?? 0),
                    DateTimeOffset.FromUnixTimeSeconds(Int(d, "time_created") ?? 0),
                    ULong(d, "file_size"), (uint)(Int(d, "subscriptions") ?? 0), 0, 0,
                    d.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Array
                        ? tags.EnumerateArray().Select(t => Str(t, "tag")).Where(t => t.Length > 0).ToList() : [],
                    ULong(d, "hcontent_file"), Str(d, "file_url"), Str(d, "filename"), Int(d, "banned") == 1));
            }
        }
        return result;
    }

    /// <summary>Installed Workshop MODs whose item was updated after we installed it, checked without a login.</summary>
    public async Task<IReadOnlyList<(ModUpdate Update, WorkshopItem Item)>> CheckUpdatesAsync(CancellationToken ct)
    {
        var installed = sources.All()
            .Where(kv => kv.Value.Kind == ModSourceKind.Workshop && ulong.TryParse(kv.Value.ItemId, out _)).ToList();
        if (installed.Count == 0) return [];
        var items = (await DetailsAsync(installed.Select(kv => ulong.Parse(kv.Value.ItemId, CultureInfo.InvariantCulture)), ct)).ToDictionary(i => i.Id);
        return installed
            .Where(kv => items.TryGetValue(ulong.Parse(kv.Value.ItemId, CultureInfo.InvariantCulture), out var item)
                && item.Updated.ToUnixTimeSeconds() > kv.Value.UpdatedAt)
            .Select(kv =>
            {
                var item = items[ulong.Parse(kv.Value.ItemId, CultureInfo.InvariantCulture)];
                return (new ModUpdate(kv.Key, kv.Value, item.Updated.ToUnixTimeSeconds(), null, null), item);
            })
            .ToList();
    }

    public Task<IReadOnlyList<SupplyStationBranch>> BranchesAsync(ulong itemId, CancellationToken ct) => Station.BranchesAsync(itemId, ct);

    /// <summary>
    /// Downloads the item through the Spire Supply Station and imports its MODs into the library, replacing older copies.
    /// <paramref name="item"/> (public details, optional) supplies the title and update time for the source record.
    /// </summary>
    public async Task<ModImportResult> InstallAsync(
        ulong itemId, WorkshopItem? item, SupplyStationBranch? branch, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        if (item?.Banned == true) throw new SteamDownloadException("这个物品已被 Steam 封禁，不能下载。");
        string staging = paths.NewStagingDirectory();
        try
        {
            string content = Path.Combine(staging, "content");
            var downloaded = await Station.DownloadAsync(itemId, branch, content, progress, ct);
            progress?.Report(new DownloadProgress("正在导入 MOD…", 0, 0, 0, 0));
            var result = await Task.Run(() => library.Import(content, replaceExisting: true, ct), ct);
            if (result.Imported.Count == 0) throw new ModImportException("下载的内容里没有找到 MOD（缺少 MOD 清单文件）。");
            string title = item?.Title ?? (downloaded.Title.Length > 0 ? downloaded.Title : $"物品 {itemId}");
            long updated = item?.Updated.ToUnixTimeSeconds() ?? DateTimeOffset.Now.ToUnixTimeSeconds();
            sources.Set(result.Imported.Select(m => m.Id), new ModSource(
                ModSourceKind.Workshop, itemId.ToString(CultureInfo.InvariantCulture), StationFilePrefix + downloaded.Branch,
                title, updated, downloaded.ContentVersion, DateTimeOffset.Now));
            return result;
        }
        finally
        {
            FileUtil.DeleteDirectory(staging);
        }
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static long? Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.ValueKind switch
    {
        JsonValueKind.Number when v.TryGetInt64(out long n) => n,
        JsonValueKind.String when long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) => n,
        _ => null,
    } : null;

    private static ulong ULong(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.ValueKind switch
    {
        JsonValueKind.Number when v.TryGetUInt64(out ulong n) => n,
        JsonValueKind.String when ulong.TryParse(v.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out ulong n) => n,
        _ => 0,
    } : 0;
}
