using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sts2Launcher.Core.Steam;

/// <summary>
/// Browsing and searching the Workshop without a login, the way the Android launcher does it
/// (<c>SteamWorkshopCatalog.searchPublic</c>): read the public steamcommunity.com browse page, take the item IDs in
/// its order, then fill in full details through the public GetPublishedFileDetails API. The page comes in two shapes:
/// the current server-rendered one with its data as JSON, and the older HTML item grid.
/// </summary>
public sealed partial class AnonymousWorkshop
{
    private const string BrowseUrl = "https://steamcommunity.com/workshop/browse/";

    public async Task<WorkshopPage> BrowseAsync(string search, WorkshopSort sort, int page, CancellationToken ct)
    {
        page = Math.Max(1, page);
        using var request = new HttpRequestMessage(HttpMethod.Get, BrowsePageUrl(search, sort, page));
        request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Sts2Launcher");
        request.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
        using var response = await _http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var parsed = ParseBrowsePage(await response.Content.ReadAsStringAsync(ct), page, WorkshopClient.PageSize);

        // Full details (size, manifest, tags) come from the API; the page's own fields are the fallback.
        Dictionary<ulong, WorkshopItem> details = [];
        try
        {
            foreach (var item in await DetailsAsync(parsed.Items.Select(i => i.Id), ct)) details[item.Id] = item;
        }
        catch (HttpRequestException)
        {
        }
        catch (JsonException)
        {
        }
        var items = parsed.Items.Select(i => details.TryGetValue(i.Id, out var full) ? Merge(full, i) : i).ToList();
        return new WorkshopPage(parsed.Total, items, parsed.TotalIsEstimate);
    }

    internal static string BrowsePageUrl(string search, WorkshopSort sort, int page)
    {
        string text = search.Trim();
        // Relevance when searching from the default sort, like the signed-in query (RankedByTextSearch).
        (string sortKey, int? days) = sort switch
        {
            WorkshopSort.Trending when text.Length > 0 => ("textsearch", (int?)null),
            WorkshopSort.Trending => ("trend", 7),
            WorkshopSort.MostSubscribed => ("totaluniquesubscribers", -1),
            WorkshopSort.TopRated => ("toprated", null),
            WorkshopSort.Newest => ("mostrecent", null),
            _ => ("lastupdated", null),
        };
        var query = new List<(string, string)>
        {
            ("appid", GameConstants.SteamAppId.ToString(CultureInfo.InvariantCulture)),
            ("searchtext", text),
            ("childpublishedfileid", "0"),
            ("l", "schinese"),
            ("browsesort", sortKey),
            ("section", "readytouseitems"),
            ("actualsort", sortKey),
            ("p", page.ToString(CultureInfo.InvariantCulture)),
            ("numperpage", WorkshopClient.PageSize.ToString(CultureInfo.InvariantCulture)),
        };
        if (days is int d) query.Add(("days", d.ToString(CultureInfo.InvariantCulture)));
        return BrowseUrl + "?" + string.Join("&", query.Select(q => q.Item1 + "=" + Uri.EscapeDataString(q.Item2)));
    }

    internal static WorkshopPage ParseBrowsePage(string html, int page, int pageSize) =>
        ParseServerRendered(html, page, pageSize) ?? ParseItemGrid(html, page, pageSize);

    /// <summary>The current page: a JSON blob whose queryData holds the result list with paging counts.</summary>
    private static WorkshopPage? ParseServerRendered(string html, int page, int pageSize)
    {
        JsonElement? context = null;
        var script = SsrDataScript().Match(html);
        if (script.Success)
        {
            try
            {
                using var doc = JsonDocument.Parse(script.Groups[1].Value);
                if (doc.RootElement.TryGetProperty("renderContext", out var rc)) context = rc.Clone();
            }
            catch (JsonException)
            {
            }
        }
        if (context == null && SsrRenderContext().Match(html) is { Success: true } literal)
        {
            try
            {
                string? decoded = JsonSerializer.Deserialize<string>("\"" + literal.Groups[1].Value + "\"");
                if (decoded != null)
                {
                    using var doc = JsonDocument.Parse(decoded);
                    context = doc.RootElement.Clone();
                }
            }
            catch (JsonException)
            {
            }
        }
        if (context is not { } ctx || !ctx.TryGetProperty("queryData", out var queryData)) return null;

        JsonElement queries;
        try
        {
            using var doc = JsonDocument.Parse(queryData.ValueKind == JsonValueKind.String ? queryData.GetString()! : queryData.GetRawText());
            if (!doc.RootElement.TryGetProperty("queries", out var q) || q.ValueKind != JsonValueKind.Array) return null;
            queries = q.Clone();
        }
        catch (JsonException)
        {
            return null;
        }

        foreach (var entry in queries.EnumerateArray())
        {
            if (!entry.TryGetProperty("state", out var state) || !state.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("results", out var results)
                || results.ValueKind != JsonValueKind.Array || !data.TryGetProperty("current_page", out _)) continue;
            var items = new List<WorkshopItem>();
            foreach (var r in results.EnumerateArray())
            {
                ulong id = ULong(r, "publishedfileid");
                if (id == 0) continue;
                string title = Str(r, "title");
                items.Add(Basic(id, title, StripTags(Str(r, "short_description")), Str(r, "preview_url"),
                    Int(r, "time_updated") ?? 0, ULong(r, "file_size"), (uint)(Int(r, "subscriptions") ?? 0)));
            }
            int current = (int)Math.Max(1, Int(data, "current_page") ?? page);
            int totalPages = (int)Math.Max(current, Int(data, "total_pages") ?? current);
            long totalCount = Int(data, "total_count") ?? 0;
            return totalCount > 0
                ? new WorkshopPage((uint)totalCount, items)
                : new WorkshopPage(Estimate(current, pageSize, items.Count, current < totalPages), items, TotalIsEstimate: true);
        }
        return null;
    }

    /// <summary>The older page: one div per item, and a pager link when there is a next page.</summary>
    private static WorkshopPage ParseItemGrid(string html, int page, int pageSize)
    {
        var descriptions = new Dictionary<ulong, string>();
        foreach (Match hover in HoverData().Matches(html))
        {
            try
            {
                using var doc = JsonDocument.Parse(hover.Groups[2].Value);
                descriptions[ulong.Parse(hover.Groups[1].Value, CultureInfo.InvariantCulture)] = StripTags(Str(doc.RootElement, "description"));
            }
            catch (Exception e) when (e is JsonException or FormatException or OverflowException)
            {
            }
        }
        var items = new List<WorkshopItem>();
        foreach (Match block in ItemBlock().Matches(html))
        {
            string body = block.Groups[1].Value;
            if (IdParameter().Match(WebUtility.HtmlDecode(body)) is not { Success: true } idMatch
                || !ulong.TryParse(idMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong id)
                || items.Any(i => i.Id == id)) continue;
            items.Add(Basic(id, StripTags(ItemTitle().Match(body).Groups[1].Value), descriptions.GetValueOrDefault(id, ""),
                WebUtility.HtmlDecode(ItemPreview().Match(body).Groups[1].Value), 0, 0, 0));
        }
        bool hasNext = html.Contains($"&p={page + 1}", StringComparison.Ordinal) || html.Contains($"&amp;p={page + 1}", StringComparison.Ordinal);
        return new WorkshopPage(Estimate(page, pageSize, items.Count, hasNext), items, TotalIsEstimate: true);
    }

    private static uint Estimate(int page, int pageSize, int count, bool hasNext) =>
        (uint)Math.Max(count, hasNext ? page * pageSize + 1 : (page - 1) * pageSize + count);

    private static WorkshopItem Basic(ulong id, string title, string description, string preview, long updated, ulong size, uint subscriptions) =>
        new(id, title.Length == 0 ? $"物品 {id}" : title, description, preview, DateTimeOffset.FromUnixTimeSeconds(updated),
            DateTimeOffset.FromUnixTimeSeconds(0), size, subscriptions, 0, 0, [], 0, "", "", false);

    /// <summary>API details win; the browse page fills what the API left empty.</summary>
    private static WorkshopItem Merge(WorkshopItem full, WorkshopItem page) => full with
    {
        Description = full.Description.Length > 0 ? full.Description : page.Description,
        PreviewUrl = full.PreviewUrl.Length > 0 ? full.PreviewUrl : page.PreviewUrl,
    };

    private static string StripTags(string html) =>
        WhiteSpace().Replace(WebUtility.HtmlDecode(Tags().Replace(html.Replace("<br>", " ", StringComparison.OrdinalIgnoreCase), " ")), " ").Trim();

    [GeneratedRegex("""<script\b[^>]*\sid\s*=\s*["']valve-ssr-data["'][^>]*>(.*?)</script\s*>""", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex SsrDataScript();

    [GeneratedRegex("""window\.SSR\.renderContext=JSON\.parse\("(.+?)"\);""", RegexOptions.Singleline)]
    private static partial Regex SsrRenderContext();

    [GeneratedRegex("""<div\b[^>]*class="workshopItem"[^>]*>(.*?<div class="workshopItemAuthorName ellipsis">.*?</div>.*?)</div>""", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ItemBlock();

    [GeneratedRegex("""class="workshopItemTitle ellipsis">(.*?)</div>""", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ItemTitle();

    [GeneratedRegex("""class="workshopItemPreviewImage[^"]*"\s+src="([^"]+)""", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ItemPreview();

    [GeneratedRegex("""SharedFileBindMouseHover\(\s*"sharedfile_(\d+)"\s*,\s*false\s*,\s*(\{.*?\})\s*\);""", RegexOptions.Singleline)]
    private static partial Regex HoverData();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhiteSpace();
}
