using System.Collections.ObjectModel;
using System.Diagnostics;
using Sts2Launcher.Core;
using Sts2Launcher.Core.Mods;
using Sts2Launcher.Core.Steam;

namespace Sts2Launcher.App;

public sealed record Choice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>The Workshop tab: search, subscriptions, install and update Workshop MODs.</summary>
public sealed class WorkshopViewModel : TaskViewModel
{
    private readonly LauncherService _launcher;
    private readonly SteamService _steam;
    private readonly Action _modsChanged;
    private WorkshopItem? _selected;
    private string _searchText = "";
    private Choice<WorkshopSort> _sort;
    private int _page = 1;
    private uint _total;
    private bool _showingSubscriptions;
    private string _summary = "";
    private bool _loadedOnce;

    public WorkshopViewModel(LauncherService launcher, SteamService steam, Action modsChanged, Action<string> log) : base(log)
    {
        _launcher = launcher;
        _steam = steam;
        _modsChanged = modsChanged;
        _sort = Sorts[0];

        SearchCommand = new RelayCommand(() => Load(1, subscriptions: false), () => !IsWorking);
        SubscriptionsCommand = new RelayCommand(() => Load(1, subscriptions: true), () => !IsWorking);
        PreviousPageCommand = new RelayCommand(() => Load(_page - 1, _showingSubscriptions), () => !IsWorking && _page > 1);
        NextPageCommand = new RelayCommand(() => Load(_page + 1, _showingSubscriptions),
            () => !IsWorking && _page * WorkshopClient.PageSize < _total);
        InstallCommand = new RelayCommand(Install, () => !IsWorking && Selected != null);
        SubscribeCommand = new RelayCommand(() => SetSubscribed(true), () => !IsWorking && Selected != null);
        UnsubscribeCommand = new RelayCommand(() => SetSubscribed(false), () => !IsWorking && Selected != null);
        OpenPageCommand = new RelayCommand(() => OpenUrl(Selected!.Url), () => Selected != null);
        CheckUpdatesCommand = new RelayCommand(CheckUpdates, () => !IsWorking);
        InstallSubscriptionsCommand = new RelayCommand(InstallAllSubscriptions, () => !IsWorking);
        LookupCommand = new RelayCommand(Lookup, () => !IsWorking);
        AboutStationCommand = new RelayCommand(() => Dialogs.Info(StationAbout));
        OpenStationCommand = new RelayCommand(() => OpenUrl(SupplyStationClient.BaseUrl));
    }

    private const string StationAbout =
        "尖塔补给站是 apricityx 维护的第三方 Steam 创意工坊索引与下载辅助服务（安卓启动器同款）。\n\n"
        + "开启后，启动器从站点获取下载信息和临时授权，再从 Steam CDN 下载公开 MOD，并按清单校验每个文件。不需要、也不会向站点提供 Steam 账号、密码或登录令牌，没有 Steam 账号或账号没买游戏也能用。\n\n"
        + "版权声明：MOD 内容及署名归各自作者所有；站点名称与程序归其权利人所有。Steam / Valve 与 Mega Crit 的名称和商标归各自所有者。本启动器与第三方站点均非官方，也不代表官方授权。此功能不提供游戏本体，不授予游戏或 MOD 的使用许可，也不保证文件安全或服务可用。\n\n"
        + "感谢 apricityx 提供尖塔补给站，感谢所有 MOD 作者。";

    public RelayCommand LookupCommand { get; }
    public RelayCommand AboutStationCommand { get; }
    public RelayCommand OpenStationCommand { get; }

    private string _itemIdText = "";
    public string ItemIdText
    {
        get => _itemIdText;
        set => Set(ref _itemIdText, value ?? "");
    }

    public bool UseSupplyStation
    {
        get => _launcher.State.UseSupplyStation;
        set
        {
            if (value && !_launcher.State.UseSupplyStation
                && !Dialogs.Confirm(StationAbout + "\n\n确定改用尖塔补给站下载创意工坊 MOD 吗？（随时可以关掉，恢复用 Steam 账号下载）"))
            {
                Raise();
                return;
            }
            _launcher.State.UseSupplyStation = value;
            _launcher.Save();
            Raise();
            Log(value ? "创意工坊改用尖塔补给站下载。" : "创意工坊改回用 Steam 账号下载。");
        }
    }

    private AnonymousWorkshop Anonymous => _launcher.AnonymousWorkshop;

    /// <summary>Downloads one item with whichever source is selected.</summary>
    private async Task<ModImportResult> InstallItemAsync(WorkshopItem item, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        if (!UseSupplyStation)
        {
            if (!_steam.IsLoggedOn) throw new SteamLoginException("还没有登录 Steam。登录后再下载，或者勾选“用尖塔补给站下载（免登录）”。");
            return await Client().InstallAsync(item, progress, ct);
        }
        var branches = await Anonymous.BranchesAsync(item.Id, ct);
        var branch = branches.FirstOrDefault(b => b.Branch == SupplyStationClient.DefaultBranch) ?? branches.FirstOrDefault();
        if (branch == null) throw new SteamDownloadException("尖塔补给站没有这个物品可下载的版本。可以稍后再试，或关掉尖塔补给站改用 Steam 下载。");
        Log($"尖塔补给站：{item.Title} 使用分支 {branch.Label}");
        try
        {
            return await Anonymous.InstallAsync(item.Id, item, branch, progress, ct);
        }
        catch (SteamDownloadException ex)
        {
            throw new SteamDownloadException($"尖塔补给站下载失败：{ex.Message}\n\n请稍后重试，或关掉“用尖塔补给站下载”后用 Steam 账号下载。", ex);
        }
    }

    private async void Lookup()
    {
        var id = AnonymousWorkshop.ParseItemId(ItemIdText);
        if (id == null)
        {
            Dialogs.Error("请输入创意工坊物品 ID，或者粘贴物品页面链接（含 ?id=数字）。");
            return;
        }
        await Work("正在查找物品…", async ct =>
        {
            var items = await Anonymous.DetailsAsync([id.Value], ct);
            if (items.Count == 0)
            {
                Dialogs.Error($"没有找到《杀戮尖塔 2》的创意工坊物品 {id}（可能不存在、已隐藏，或不是这个游戏的）。");
                return;
            }
            Items.Clear();
            foreach (var item in items) Items.Add(item);
            Selected = Items[0];
            _total = 1;
            Summary = "按 ID 查找";
        });
    }

    public IReadOnlyList<Choice<WorkshopSort>> Sorts { get; } =
    [
        new(WorkshopSort.Trending, "本周热门"),
        new(WorkshopSort.MostSubscribed, "订阅最多"),
        new(WorkshopSort.TopRated, "评价最高"),
        new(WorkshopSort.Newest, "最新发布"),
        new(WorkshopSort.RecentlyUpdated, "最近更新"),
    ];

    public ObservableCollection<WorkshopItem> Items { get; } = [];

    public RelayCommand SearchCommand { get; }
    public RelayCommand SubscriptionsCommand { get; }
    public RelayCommand PreviousPageCommand { get; }
    public RelayCommand NextPageCommand { get; }
    public RelayCommand InstallCommand { get; }
    public RelayCommand SubscribeCommand { get; }
    public RelayCommand UnsubscribeCommand { get; }
    public RelayCommand OpenPageCommand { get; }
    public RelayCommand CheckUpdatesCommand { get; }
    public RelayCommand InstallSubscriptionsCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set => Set(ref _searchText, value ?? "");
    }

    public Choice<WorkshopSort> Sort
    {
        get => _sort;
        set => Set(ref _sort, value);
    }

    public WorkshopItem? Selected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value)) Raise(nameof(SelectedInstalledText));
        }
    }

    /// <summary>Which library MODs came from the selected item, if any.</summary>
    public string SelectedInstalledText
    {
        get
        {
            if (Selected == null) return "";
            string id = Selected.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var mods = _launcher.ModSources.All()
                .Where(kv => kv.Value.Kind == ModSourceKind.Workshop && kv.Value.ItemId == id)
                .Select(kv => kv.Key).ToList();
            if (mods.Count == 0) return "未安装";
            bool outdated = _launcher.ModSources.Get(mods[0])!.UpdatedAt < Selected.Updated.ToUnixTimeSeconds();
            return $"已安装：{string.Join("、", mods)}" + (outdated ? "（有更新）" : "");
        }
    }

    public string Summary
    {
        get => _summary;
        private set => Set(ref _summary, value);
    }

    private WorkshopClient Client() => _steam.Workshop(_launcher.Mods, _launcher.ModSources);

    /// <summary>Shows this week's popular items the first time the page is opened (no login needed).</summary>
    public void LoadIfEmpty()
    {
        if (_loadedOnce || IsWorking) return;
        Load(1, subscriptions: false);
    }

    private async void Load(int page, bool subscriptions)
    {
        if (page < 1) return;
        _loadedOnce = true;
        await Work(subscriptions ? "正在读取订阅…" : "正在搜索创意工坊…", async ct =>
        {
            if (subscriptions && !_steam.IsLoggedOn) throw new SteamLoginException("“我的订阅”需要先登录 Steam。浏览、搜索和用尖塔补给站下载都不用登录。");
            // Signed in: Steam's own query service. Otherwise the public Workshop pages, like the Android launcher.
            var result = subscriptions
                ? await Client().SubscriptionsAsync(page, ct)
                : _steam.IsLoggedOn
                    ? await Client().QueryAsync(SearchText, Sort.Value, page, ct)
                    : await Anonymous.BrowseAsync(SearchText, Sort.Value, page, ct);
            _page = page;
            _total = result.Total;
            _showingSubscriptions = subscriptions;
            Items.Clear();
            foreach (var item in result.Items) Items.Add(item);
            Selected = Items.FirstOrDefault();
            int pages = (int)Math.Max(1, (result.Total + WorkshopClient.PageSize - 1) / WorkshopClient.PageSize);
            string what = subscriptions ? "我的订阅" : SearchText.Trim().Length > 0 ? "搜索结果" : Sort.Label;
            Summary = result.TotalIsEstimate
                ? $"{what}：第 {page} 页" + (result.Items.Count == 0 ? "，没有结果" : "")
                : $"{what}：共 {result.Total} 个，第 {page}/{pages} 页";
        });
    }

    private async void Install()
    {
        var item = Selected!;
        await Work($"正在安装 {item.Title}…", async ct =>
        {
            var result = await InstallItemAsync(item, DownloadProgress(), ct);
            _modsChanged();
            Raise(nameof(SelectedInstalledText));
            Log($"已从创意工坊安装 {item.Title}：{string.Join("、", result.Imported.Select(m => m.Id))}");
        });
    }

    private async void InstallAllSubscriptions()
    {
        if (!Dialogs.Confirm("下载并安装你订阅的所有《杀戮尖塔 2》创意工坊物品？已安装的会更新到最新版。")) return;
        await Work("正在读取订阅…", async ct =>
        {
            var client = Client();
            var all = new List<WorkshopItem>();
            for (int page = 1; ; page++)
            {
                var result = await client.SubscriptionsAsync(page, ct);
                all.AddRange(result.Items);
                if (result.Items.Count == 0 || all.Count >= result.Total) break;
            }
            await InstallMany(all, ct);
        });
    }

    private async void CheckUpdates()
    {
        await Work("正在检查创意工坊更新…", async ct =>
        {
            var updates = _steam.IsLoggedOn ? await Client().CheckUpdatesAsync(ct) : await Anonymous.CheckUpdatesAsync(ct);
            if (updates.Count == 0)
            {
                Dialogs.Info("从创意工坊安装的 MOD 都是最新的。");
                return;
            }
            var items = updates.Select(u => u.Item).DistinctBy(i => i.Id).ToList();
            if (!Dialogs.Confirm("这些创意工坊物品有更新：\n" + string.Join("\n", items.Select(i => $"· {i.Title}（{i.UpdatedText}）"))
                + "\n\n现在更新吗？")) return;
            await InstallMany(items, ct);
        });
    }

    private async Task InstallMany(IReadOnlyList<WorkshopItem> items, CancellationToken ct)
    {
        var failed = new List<string>();
        for (int i = 0; i < items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            WorkText = $"正在安装 {i + 1}/{items.Count}：{items[i].Title}";
            try
            {
                await InstallItemAsync(items[i], null, ct);
                Log($"已安装 {items[i].Title}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed.Add($"{items[i].Title}：{ex.Message}");
            }
        }
        _modsChanged();
        Raise(nameof(SelectedInstalledText));
        Dialogs.Info(failed.Count == 0
            ? $"已安装 {items.Count} 个物品。"
            : $"安装了 {items.Count - failed.Count} 个，{failed.Count} 个失败：\n" + string.Join("\n", failed));
    }

    private async void SetSubscribed(bool subscribed)
    {
        var item = Selected!;
        await Work(subscribed ? "正在订阅…" : "正在取消订阅…", async ct =>
        {
            await Client().SetSubscribedAsync(item.Id, subscribed, ct);
            Log((subscribed ? "已订阅 " : "已取消订阅 ") + item.Title);
        });
    }

    internal static void OpenUrl(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
}
