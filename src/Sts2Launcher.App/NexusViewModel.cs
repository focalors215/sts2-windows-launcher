using System.Collections.ObjectModel;
using System.Windows;
using Sts2Launcher.Core;
using Sts2Launcher.Core.Mods;
using Sts2Launcher.Core.Nexus;

namespace Sts2Launcher.App;

/// <summary>The NexusMods tab: browse and search, pick a file, install; handles nxm:// links from the website.</summary>
public sealed class NexusViewModel : TaskViewModel
{
    private readonly LauncherService _launcher;
    private readonly NexusKeyStore _keys;
    private readonly Action _modsChanged;
    private NexusClient _client;
    private NexusUser? _user;
    private NexusMod? _selected;
    private NexusFile? _selectedFile;
    private string _searchText = "";
    private Choice<NexusSort> _sort;
    private bool _includeAdult;
    private int _page = 1;
    private int _total;
    private string _summary = "";
    private string _keyStatus = "";
    private int _filesRequest;

    public NexusViewModel(LauncherService launcher, NexusKeyStore keys, Action modsChanged, Action<string> log) : base(log)
    {
        _launcher = launcher;
        _keys = keys;
        _modsChanged = modsChanged;
        _sort = Sorts[0];
        _client = NewClient(keys.Load());

        SetKeyCommand = new RelayCommand(SetKey, () => !IsWorking);
        ClearKeyCommand = new RelayCommand(ClearKey, () => !IsWorking && _client.HasKey);
        GetKeyCommand = new RelayCommand(() => WorkshopViewModel.OpenUrl("https://www.nexusmods.com/settings/api-keys"));
        SearchCommand = new RelayCommand(() => Load(1), () => !IsWorking);
        PreviousPageCommand = new RelayCommand(() => Load(_page - 1), () => !IsWorking && _page > 1);
        NextPageCommand = new RelayCommand(() => Load(_page + 1), () => !IsWorking && _page * NexusClient.PageSize < _total);
        InstallCommand = new RelayCommand(Install, () => !IsWorking && Selected != null && SelectedFile != null);
        OpenPageCommand = new RelayCommand(() => WorkshopViewModel.OpenUrl(Selected!.Url), () => Selected != null);
        PasteNxmCommand = new RelayCommand(PasteNxm, () => !IsWorking);
        RegisterHandlerCommand = new RelayCommand(RegisterHandler);
        CheckUpdatesCommand = new RelayCommand(CheckUpdates, () => !IsWorking && _client.HasKey);

        UpdateKeyStatus();
        if (_client.HasKey) _ = ValidateKey(quiet: true);
    }

    public IReadOnlyList<Choice<NexusSort>> Sorts { get; } =
    [
        new(NexusSort.Downloads, "下载最多"),
        new(NexusSort.Endorsements, "点赞最多"),
        new(NexusSort.Updated, "最近更新"),
        new(NexusSort.Newest, "最新发布"),
    ];

    public ObservableCollection<NexusMod> Items { get; } = [];
    public ObservableCollection<NexusFile> Files { get; } = [];

    public RelayCommand SetKeyCommand { get; }
    public RelayCommand ClearKeyCommand { get; }
    public RelayCommand GetKeyCommand { get; }
    public RelayCommand SearchCommand { get; }
    public RelayCommand PreviousPageCommand { get; }
    public RelayCommand NextPageCommand { get; }
    public RelayCommand InstallCommand { get; }
    public RelayCommand OpenPageCommand { get; }
    public RelayCommand PasteNxmCommand { get; }
    public RelayCommand RegisterHandlerCommand { get; }
    public RelayCommand CheckUpdatesCommand { get; }

    public string KeyStatus
    {
        get => _keyStatus;
        private set => Set(ref _keyStatus, value);
    }

    public bool IsHandlerRegistered => NxmProtocol.IsRegistered();

    public string SearchText
    {
        get => _searchText;
        set => Set(ref _searchText, value ?? "");
    }

    public Choice<NexusSort> Sort
    {
        get => _sort;
        set => Set(ref _sort, value);
    }

    public bool IncludeAdult
    {
        get => _includeAdult;
        set => Set(ref _includeAdult, value);
    }

    public string Summary
    {
        get => _summary;
        private set => Set(ref _summary, value);
    }

    public NexusMod? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value)) return;
            Raise(nameof(SelectedInstalledText));
            LoadFiles(value);
        }
    }

    public NexusFile? SelectedFile
    {
        get => _selectedFile;
        set => Set(ref _selectedFile, value);
    }

    public string SelectedInstalledText
    {
        get
        {
            if (Selected == null) return "";
            string id = Selected.ModId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var installed = _launcher.ModSources.All().Where(kv => kv.Value.Kind == ModSourceKind.Nexus && kv.Value.ItemId == id).ToList();
            return installed.Count == 0
                ? "未安装"
                : $"已安装：{string.Join("、", installed.Select(kv => kv.Key))}（文件版本 {installed[0].Value.Version}）";
        }
    }

    /// <summary>Installs the file an nxm:// link points to. Called for links pasted in or passed to the exe.</summary>
    public async Task HandleNxmLink(string text)
    {
        var link = NxmLink.TryParse(text);
        if (link == null)
        {
            Dialogs.Error("这不是有效的 nxm 链接。");
            return;
        }
        if (!link.GameDomain.Equals(NexusClient.GameDomain, StringComparison.OrdinalIgnoreCase))
        {
            Dialogs.Error($"这个链接是 {link.GameDomain} 的 MOD，不是《杀戮尖塔 2》的。");
            return;
        }
        if (!_client.HasKey)
        {
            Dialogs.Error("请先在 NexusMods 页面填写 API 密钥，然后再在网页上点一次下载。");
            return;
        }
        await Work("正在处理 NexusMods 下载链接…", async ct =>
        {
            var mod = await _client.GetModAsync(link.ModId, ct) ?? throw new NexusException($"找不到 MOD {link.ModId}。");
            var file = (await _client.GetFilesAsync(link.ModId, ct)).FirstOrDefault(f => f.FileId == link.FileId)
                ?? throw new NexusException($"MOD {mod.Name} 里找不到文件 {link.FileId}。");
            await InstallCore(mod, file, link.Key, link.Expires, ct);
        });
    }

    private NexusClient NewClient(string? key) => new(key, _launcher.Paths, _launcher.Mods, _launcher.ModSources);

    private void UpdateKeyStatus()
    {
        KeyStatus = !_client.HasKey
            ? "未填写 API 密钥：可以浏览和搜索，下载需要密钥。"
            : _user == null ? "已保存 API 密钥。" : $"已登录：{_user.Name}（{(_user.IsPremium ? "高级会员，可直接下载" : "普通会员，需要在网页上点下载")}）";
        CommandManagerRefresh();
    }

    private async void SetKey()
    {
        string? key = Dialogs.Prompt(
            "粘贴你的 NexusMods 个人 API 密钥（在 nexusmods.com → 设置 → API Keys 页面底部）。密钥会加密保存在本机。");
        if (key == null) return;
        var candidate = NewClient(key);
        await Work("正在验证 API 密钥…", async ct =>
        {
            var user = await candidate.ValidateKeyAsync(ct);
            _keys.Save(key);
            _client = candidate;
            _user = user;
            UpdateKeyStatus();
            Log($"NexusMods 已登录：{user.Name}");
        });
    }

    private void ClearKey()
    {
        if (!Dialogs.Confirm("删除本机保存的 NexusMods API 密钥？")) return;
        _keys.Clear();
        _client = NewClient(null);
        _user = null;
        UpdateKeyStatus();
    }

    private async Task ValidateKey(bool quiet)
    {
        try
        {
            _user = await _client.ValidateKeyAsync(CancellationToken.None);
        }
        catch (Exception ex) when (quiet)
        {
            Log("NexusMods 密钥验证失败：" + ex.Message);
        }
        UpdateKeyStatus();
    }

    private async void Load(int page)
    {
        if (page < 1) return;
        await Work("正在搜索 NexusMods…", async ct =>
        {
            var result = await _client.SearchAsync(SearchText, Sort.Value, page, IncludeAdult, ct);
            _page = page;
            _total = result.Total;
            Items.Clear();
            foreach (var mod in result.Items) Items.Add(mod);
            Selected = Items.FirstOrDefault();
            int pages = Math.Max(1, (result.Total + NexusClient.PageSize - 1) / NexusClient.PageSize);
            Summary = $"共 {result.Total} 个，第 {page}/{pages} 页";
        });
    }

    private async void LoadFiles(NexusMod? mod)
    {
        Files.Clear();
        SelectedFile = null;
        if (mod == null) return;
        int request = ++_filesRequest;
        try
        {
            var files = await _client.GetFilesAsync(mod.ModId, CancellationToken.None);
            if (request != _filesRequest) return;
            foreach (var file in files) Files.Add(file);
            SelectedFile = Files.FirstOrDefault(f => f.Category.Equals("MAIN", StringComparison.OrdinalIgnoreCase)) ?? Files.FirstOrDefault();
        }
        catch (Exception ex)
        {
            if (request == _filesRequest) Log($"读取 {mod.Name} 的文件列表失败：{ex.Message}");
        }
    }

    private async void Install()
    {
        var mod = Selected!;
        var file = SelectedFile!;
        if (!_client.HasKey)
        {
            Dialogs.Error("下载需要 NexusMods API 密钥。请先点“填写 API 密钥”。");
            return;
        }
        await Work($"正在安装 {mod.Name}…", ct => InstallCore(mod, file, null, null, ct));
    }

    private async Task InstallCore(NexusMod mod, NexusFile file, string? key, string? expires, CancellationToken ct)
    {
        try
        {
            var result = await _client.InstallAsync(mod, file, key, expires, DownloadProgress(), ct);
            _modsChanged();
            Raise(nameof(SelectedInstalledText));
            Log($"已从 NexusMods 安装 {mod.Name} {file.Version}：{string.Join("、", result.Imported.Select(m => m.Id))}");
        }
        catch (NexusException ex) when (ex.NeedsWebsite && key == null)
        {
            string hint = IsHandlerRegistered
                ? "已为你打开文件页面。在网页上点“Mod Manager Download”，启动器会自动接着下载。"
                : "已为你打开文件页面。在网页上点“Mod Manager Download”，然后复制 nxm:// 链接，回到这里点“粘贴 nxm 链接”。\n"
                  + "（也可以点“设为 nxm 链接处理程序”，以后网页上点下载就会直接交给启动器。）";
            WorkshopViewModel.OpenUrl($"{mod.Url}?tab=files&file_id={file.FileId}");
            Dialogs.Info("普通会员不能直接通过 API 下载。\n\n" + hint);
        }
    }

    private async void PasteNxm()
    {
        string? text = Dialogs.Prompt("粘贴 nxm:// 链接：");
        if (text != null) await HandleNxmLink(text);
    }

    private void RegisterHandler()
    {
        try
        {
            NxmProtocol.Register();
            Raise(nameof(IsHandlerRegistered));
            Dialogs.Info("已设置：以后在 NexusMods 网页上点“Mod Manager Download”，会交给这个启动器下载。\n"
                + "如果之前装过 Vortex 等 MOD 管理器，它们之后可能会再把这项设置改回去。");
        }
        catch (Exception ex)
        {
            Dialogs.Error("设置失败：" + ex.Message);
        }
    }

    private async void CheckUpdates()
    {
        await Work("正在检查 NexusMods 更新…", async ct =>
        {
            var updates = await _client.CheckUpdatesAsync(ct);
            if (updates.Count == 0)
            {
                Dialogs.Info("从 NexusMods 安装的 MOD 都是最新的。");
                return;
            }
            var byMod = updates.GroupBy(u => u.Update.Source.ItemId).Select(g => g.First()).ToList();
            if (!Dialogs.Confirm("这些 MOD 有新的主文件：\n"
                + string.Join("\n", byMod.Select(u => $"· {u.Update.Source.Title}：{u.Update.Source.Version} → {u.File.Version}"))
                + "\n\n现在更新吗？")) return;
            foreach (var u in byMod)
            {
                var mod = await _client.GetModAsync(int.Parse(u.Update.Source.ItemId), ct);
                if (mod != null) await InstallCore(mod, u.File, null, null, ct);
            }
        });
    }

    private static void CommandManagerRefresh() =>
        Application.Current?.Dispatcher.InvokeAsync(System.Windows.Input.CommandManager.InvalidateRequerySuggested);
}
