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
    private string _summary = "登录 Steam 后可以浏览创意工坊。";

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

    private async void Load(int page, bool subscriptions)
    {
        if (page < 1) return;
        await Work(subscriptions ? "正在读取订阅…" : "正在搜索创意工坊…", async ct =>
        {
            var client = Client();
            var result = subscriptions
                ? await client.SubscriptionsAsync(page, ct)
                : await client.QueryAsync(SearchText, Sort.Value, page, ct);
            _page = page;
            _total = result.Total;
            _showingSubscriptions = subscriptions;
            Items.Clear();
            foreach (var item in result.Items) Items.Add(item);
            Selected = Items.FirstOrDefault();
            int pages = (int)Math.Max(1, (result.Total + WorkshopClient.PageSize - 1) / WorkshopClient.PageSize);
            Summary = (subscriptions ? "我的订阅" : "搜索结果") + $"：共 {result.Total} 个，第 {page}/{pages} 页";
        });
    }

    private async void Install()
    {
        var item = Selected!;
        await Work($"正在安装 {item.Title}…", async ct =>
        {
            var result = await Client().InstallAsync(item, DownloadProgress(), ct);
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
            await InstallMany(client, all, ct);
        });
    }

    private async void CheckUpdates()
    {
        await Work("正在检查创意工坊更新…", async ct =>
        {
            var client = Client();
            var updates = await client.CheckUpdatesAsync(ct);
            if (updates.Count == 0)
            {
                Dialogs.Info("从创意工坊安装的 MOD 都是最新的。");
                return;
            }
            var items = updates.Select(u => u.Item).DistinctBy(i => i.Id).ToList();
            if (!Dialogs.Confirm("这些创意工坊物品有更新：\n" + string.Join("\n", items.Select(i => $"· {i.Title}（{i.UpdatedText}）"))
                + "\n\n现在更新吗？")) return;
            await InstallMany(client, items, ct);
        });
    }

    private async Task InstallMany(WorkshopClient client, IReadOnlyList<WorkshopItem> items, CancellationToken ct)
    {
        var failed = new List<string>();
        for (int i = 0; i < items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            WorkText = $"正在安装 {i + 1}/{items.Count}：{items[i].Title}";
            try
            {
                await client.InstallAsync(items[i], null, ct);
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
