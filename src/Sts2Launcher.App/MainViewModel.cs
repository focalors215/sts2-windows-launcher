using Sts2Launcher.Core.Updates;
using System.IO;
using System.Collections.ObjectModel;
using Sts2Launcher.Core;
using Sts2Launcher.Core.Games;
using Sts2Launcher.Core.Launch;
using Sts2Launcher.Core.Mods;
using Sts2Launcher.Core.State;
using Sts2Launcher.Core.Llm;
using Sts2Launcher.Core.Nexus;
using Sts2Launcher.Core.WebDav;
using Sts2Launcher.Core.Steam;

namespace Sts2Launcher.App;

public sealed class ModRow : ObservableObject
{
    private readonly MainViewModel _owner;
    private bool _enabled;
    private int? _order;

    public ModRow(MainViewModel owner, InstalledMod mod, bool enabled, int? order)
    {
        _owner = owner;
        Mod = mod;
        _enabled = enabled;
        _order = order;
    }

    public InstalledMod Mod { get; }
    public string Id => Mod.Id;
    public string Name => Mod.Manifest.Name;
    public string Version => Mod.Manifest.Version ?? "";
    public string Author => Mod.Manifest.Author ?? "";
    public string Dependencies => string.Join(", ", Mod.Manifest.Dependencies.Select(d => d.Id));
    public string Description => Mod.Manifest.Description ?? "";
    public string Source { get; init; } = "手动导入";

    public string OrderText => _order is { } o ? (o + 1).ToString() : "";

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (Set(ref _enabled, value)) _owner.OnModToggled(this, value);
        }
    }

    internal void Update(bool enabled, int? order)
    {
        _enabled = enabled;
        _order = order;
        Raise(nameof(Enabled));
        Raise(nameof(OrderText));
    }
}

public sealed class MainViewModel : ObservableObject
{
    private readonly LauncherService _service;
    private LaunchProfile? _selectedProfile;
    private GameRecord? _selectedGame;
    private ModRow? _selectedMod;
    private bool _isBusy;
    private string _busyText = "";
    private double _progress;
    private string _log = "";
    private string _unmanagedModsText = "";

    public MainViewModel(LauncherService service, SteamService steam, NexusKeyStore nexusKeys, WebDavService webDav, LlmSettingsStore ai)
    {
        _service = service;
        Saves = new SavesViewModel(service, webDav, AppendLog);
        Logs = new LogsViewModel(service, ai, AppendLog);
        Lan = new LanViewModel(service, AppendLog);
        Steam = new SteamViewModel(service, steam, OnGameDownloaded, AppendLog);
        Workshop = new WorkshopViewModel(service, steam, OnModsInstalled, AppendLog);
        Nexus = new NexusViewModel(service, nexusKeys, OnModsInstalled, AppendLog);
        Profiles = new ObservableCollection<LaunchProfile>(service.State.Profiles);
        Games = new ObservableCollection<GameRecord>(service.State.Games);
        _selectedProfile = service.SelectedProfile;

        LaunchCommand = new RelayCommand(Launch, () => !IsBusy);
        UnlockAllCommand = new RelayCommand(UnlockAll, () => !IsBusy);
        AutoFixCommand = new RelayCommand(AutoFix, () => !IsBusy);
        NewProfileCommand = new RelayCommand(() => AddProfile(copy: false), () => !IsBusy);
        CopyProfileCommand = new RelayCommand(() => AddProfile(copy: true), () => !IsBusy && SelectedProfile != null);
        RenameProfileCommand = new RelayCommand(RenameProfile, () => SelectedProfile != null);
        DeleteProfileCommand = new RelayCommand(DeleteProfile, () => !IsBusy && Profiles.Count > 1);

        FindSteamCommand = new RelayCommand(FindSteam, () => !IsBusy);
        AddFolderCommand = new RelayCommand(AddFolder, () => !IsBusy);
        ImportGameZipCommand = new RelayCommand(ImportGameZip, () => !IsBusy);
        RenameGameCommand = new RelayCommand(RenameGame, () => SelectedGame != null);
        RemoveGameCommand = new RelayCommand(RemoveGame, () => !IsBusy && SelectedGame != null);
        OpenGameFolderCommand = new RelayCommand(() => Dialogs.OpenFolder(SelectedGame!.Directory), () => SelectedGame != null);

        ImportModFileCommand = new RelayCommand(() => ImportMod(Dialogs.PickModFileOrZip()), () => !IsBusy);
        ImportModFolderCommand = new RelayCommand(() => ImportMod(Dialogs.PickFolder("选择包含 MOD 的文件夹")), () => !IsBusy);
        DeleteModCommand = new RelayCommand(DeleteMod, () => !IsBusy && SelectedMod != null);
        MoveModUpCommand = new RelayCommand(() => MoveMod(-1), () => SelectedMod?.Enabled == true);
        MoveModDownCommand = new RelayCommand(() => MoveMod(1), () => SelectedMod?.Enabled == true);
        OpenModLibraryCommand = new RelayCommand(() => Dialogs.OpenFolder(_service.Mods.Root));
        OpenDataFolderCommand = new RelayCommand(() => Dialogs.OpenFolder(_service.Paths.DataRoot));
        CheckUpdateCommand = new RelayCommand(() => CheckForUpdate(manual: true), () => !_checkingUpdate);
        OpenUpdatePageCommand = new RelayCommand(() => Dialogs.OpenUrl(_newRelease?.PageUrl ?? UpdateChecker.ReleasesPage));
        if (service.State.CheckForUpdates) CheckForUpdate(manual: false);
        NavigateCommand = new RelayCommand(p => CurrentPage = p as string ?? "首页");
        ToggleSidebarCommand = new RelayCommand(_ => SidebarVisible = !SidebarVisible);
        Wizard = new WizardViewModel(service, this);

        if (service.SetAsideBrokenStateFile != null)
        {
            AppendLog($"启动器配置文件损坏，已另存为 {service.SetAsideBrokenStateFile}，并使用新的配置。");
        }
        if (Games.Count == 0)
        {
            int added = _service.AddSteamGames();
            if (added > 0)
            {
                ReloadGames();
                AppendLog($"自动找到 {added} 个 Steam 版游戏。");
            }
        }
        foreach (string mod in service.BuiltinModsInstalled)
        {
            AppendLog($"已把启动器自带的 MOD 放进 MOD 库：{mod}。需要时在启动配置里勾选。");
        }
        RefreshMods();
        RefreshProfileDetails();
    }

    public SteamViewModel Steam { get; }
    public WorkshopViewModel Workshop { get; }
    public NexusViewModel Nexus { get; }
    public SavesViewModel Saves { get; }
    public LogsViewModel Logs { get; }
    public LanViewModel Lan { get; }
    public RelayCommand UnlockAllCommand { get; }
    public RelayCommand AutoFixCommand { get; }
    public RelayCommand CheckUpdateCommand { get; }
    public RelayCommand NavigateCommand { get; }
    public WizardViewModel Wizard { get; }

    private string _currentPage = "首页";
    /// <summary>The page (tab header) to show; the window follows this.</summary>
    public string CurrentPage
    {
        get => _currentPage;
        set
        {
            if (Set(ref _currentPage, value) && value == "创意工坊") Workshop.LoadIfEmpty();
        }
    }

    /// <summary>The navigation sidebar can be hidden for more room; it is shown by default so it stays discoverable.</summary>
    public bool SidebarVisible { get => _sidebarVisible; set => Set(ref _sidebarVisible, value); }
    private bool _sidebarVisible = true;
    public RelayCommand ToggleSidebarCommand { get; }

    // ----- Home page -----

    private DashboardStats? _stats;
    private int _statsVersion;

    public DashboardStats? Stats { get => _stats; private set { if (Set(ref _stats, value)) RaiseStats(); } }

    public string GreetingText => DateTime.Now.Hour switch
    {
        < 5 => "夜深了，再爬一层？",
        < 11 => "早上好，攀登者",
        < 14 => "中午好，攀登者",
        < 18 => "下午好，攀登者",
        _ => "晚上好，攀登者",
    };

    public string StatGameValue => Stats?.GameVersion ?? (Stats?.GameName != null ? "版本未知" : "还没选游戏");
    public string StatGameSub => Stats == null ? "" : Stats.GameName != null ? $"{Stats.GameName}，共 {Stats.GameCount} 个游戏" : "到“游戏”页添加，或在“启动”页选择";
    public string StatModsValue => Stats == null ? "" : Stats.EnabledMods == 0 ? "不加载 MOD" : $"启用 {Stats.EnabledMods} 个";
    public string StatModsSub => Stats == null ? "" : $"MOD 库里共 {Stats.InstalledMods} 个";
    public string StatSavesValue => Stats == null ? "" : $"{Stats.NormalSaveSlots + Stats.ModdedSaveSlots} 个栏位";
    public string StatSavesSub => Stats == null ? "" :
        Stats.SaveFiles == 0 ? "还没有存档，进一次游戏就会生成" : $"一般存档 {Stats.NormalSaveSlots} 个，MOD 存档 {Stats.ModdedSaveSlots} 个，共 {Core.Steam.GameDownloader.FormatSize((ulong)Stats.SaveBytes)}";
    public string StatSnapshotsValue => Stats == null ? "" : $"{Stats.Snapshots} 个";
    public string StatSnapshotsSub => Stats?.LastSnapshot is { } last ? "最近一次在 " + last.ToLocalTime().ToString("MM-dd HH:mm") : "还没有快照";

    // The launch profile drawn as a playing card on the home page.
    public string CardTitle => SelectedProfile?.Name ?? "";
    public string CardOrb => (Stats?.EnabledMods ?? SelectedProfile?.EnabledMods.Count ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture);
    public string CardGameText => Stats?.GameVersion ?? (Stats?.GameName != null ? "版本未知" : "还没选游戏");
    public string CardModsText
    {
        get
        {
            var ids = SelectedProfile?.EnabledMods ?? [];
            if (ids.Count == 0) return "不加载 MOD";
            string names = string.Join("、", ids.Take(4));
            return ids.Count > 4 ? $"启用 {ids.Count} 个 MOD：{names} 等" : $"启用 {ids.Count} 个 MOD：{names}";
        }
    }
    public string CardSaveText => (SelectedProfile?.IsolatedSaves == true ? "独立存档" : "共用存档") + "，渲染 " + (RenderingDriver?.Label ?? "");
    public string CardProblemText => Stats?.Errors > 0 ? $"有 {Stats.Errors} 个问题，到“启动”页查看" : "";
    public string StatusLine => Stats == null ? "" : Stats.Errors > 0 ? $"有 {Stats.Errors} 个问题需要处理才能启动，见“启动”页的检查结果。" : "一切就绪，可以启动。";
    public bool HasErrors => Stats?.Errors > 0;

    private void RaiseStats()
    {
        foreach (string name in new[] { nameof(StatGameValue), nameof(StatGameSub), nameof(StatModsValue), nameof(StatSavesValue),
                     nameof(StatSavesSub), nameof(StatSnapshotsValue), nameof(StatSnapshotsSub), nameof(StatusLine), nameof(HasErrors), nameof(GreetingText),
                     nameof(StatModsSub), nameof(StatGameValue), nameof(CardTitle), nameof(CardOrb), nameof(CardGameText),
                     nameof(CardModsText), nameof(CardSaveText), nameof(CardProblemText) })
        {
            Raise(name);
        }
    }

    /// <summary>Recomputes the home page numbers in the background.</summary>
    public async void RefreshStats()
    {
        var profile = SelectedProfile;
        if (profile == null) return;
        int version = ++_statsVersion;
        try
        {
            var stats = await Task.Run(() => _service.Stats(profile));
            if (version == _statsVersion)
            {
                Stats = stats;
                RaiseStats(); // the card also shows profile fields that are not part of the stats record
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppendLog("读取首页统计失败：" + ex.Message);
        }
    }
    public RelayCommand OpenUpdatePageCommand { get; }

    private bool _checkingUpdate;
    private LauncherRelease? _newRelease;
    private string _updateText = "";

    public string CurrentVersionText => "当前版本 " + UpdateChecker.CurrentVersion.ToString(3);
    public bool HasUpdate => _newRelease != null;
    public string UpdateText { get => _updateText; private set => Set(ref _updateText, value); }

    public bool CheckForUpdates
    {
        get => _service.State.CheckForUpdates;
        set
        {
            _service.State.CheckForUpdates = value;
            _service.Save();
            Raise();
        }
    }

    private async void CheckForUpdate(bool manual)
    {
        if (_checkingUpdate) return;
        _checkingUpdate = true;
        if (manual) UpdateText = "正在检查…";
        try
        {
            _newRelease = await new UpdateChecker().NewerAsync();
            Raise(nameof(HasUpdate));
            if (_newRelease != null)
            {
                UpdateText = $"有新版本 {_newRelease.Tag}，点“下载新版本”打开发布页。";
                AppendLog($"启动器有新版本 {_newRelease.Tag}：{_newRelease.PageUrl}");
            }
            else if (manual)
            {
                UpdateText = "已经是最新版本。";
            }
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            if (manual) UpdateText = "检查失败：" + ex.Message;
        }
        finally
        {
            _checkingUpdate = false;
        }
    }
    public ObservableCollection<LaunchProfile> Profiles { get; }
    public ObservableCollection<GameRecord> Games { get; }
    public ObservableCollection<ModRow> Mods { get; } = [];
    public ObservableCollection<string> Issues { get; } = [];

    public RelayCommand LaunchCommand { get; }
    public RelayCommand NewProfileCommand { get; }
    public RelayCommand CopyProfileCommand { get; }
    public RelayCommand RenameProfileCommand { get; }
    public RelayCommand DeleteProfileCommand { get; }
    public RelayCommand FindSteamCommand { get; }
    public RelayCommand AddFolderCommand { get; }
    public RelayCommand ImportGameZipCommand { get; }
    public RelayCommand RenameGameCommand { get; }
    public RelayCommand RemoveGameCommand { get; }
    public RelayCommand OpenGameFolderCommand { get; }
    public RelayCommand ImportModFileCommand { get; }
    public RelayCommand ImportModFolderCommand { get; }
    public RelayCommand DeleteModCommand { get; }
    public RelayCommand MoveModUpCommand { get; }
    public RelayCommand MoveModDownCommand { get; }
    public RelayCommand OpenModLibraryCommand { get; }
    public RelayCommand OpenDataFolderCommand { get; }

    public string DataRoot => _service.Paths.DataRoot;

    public LaunchProfile? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (!Set(ref _selectedProfile, value) || value == null) return;
            _service.State.SelectedProfileId = value.Id;
            _service.Save();
            RaiseProfileFields();
            RefreshMods();
            RefreshProfileDetails();
            OnSavesChanged();
        }
    }

    /// <summary>The selected profile now uses its own saves instead of the shared ones (or back).</summary>
    public bool IsolatedSaves
    {
        get => SelectedProfile?.IsolatedSaves ?? false;
        set
        {
            if (SelectedProfile == null || SelectedProfile.IsolatedSaves == value) return;
            SelectedProfile.IsolatedSaves = value;
            _service.Save();
            Raise();
            AppendLog(value
                ? $"“{SelectedProfile.Name}”改为独立存档：下次用它启动时换上它自己的存档（第一次是新存档），共用存档原样保留。"
                : $"“{SelectedProfile.Name}”改为共用存档：它的独立存档会保留，改回独立存档时还能继续用。");
            OnSavesChanged();
        }
    }

    private void OnSavesChanged()
    {
        Saves?.OnProfileChanged();
        Steam?.OnProfileChanged();
        RefreshStats();
    }

    /// <summary>The game chosen for the selected profile.</summary>
    public GameRecord? ProfileGame
    {
        get => _service.State.FindGame(SelectedProfile?.GameId);
        set
        {
            if (SelectedProfile == null || value == null || SelectedProfile.GameId == value.Id) return;
            SelectedProfile.GameId = value.Id;
            _service.Save();
            RaiseProfileFields();
            RefreshProfileDetails();
        }
    }

    public string LaunchArguments
    {
        get => SelectedProfile?.LaunchArguments ?? "";
        set
        {
            if (SelectedProfile == null || SelectedProfile.LaunchArguments == value) return;
            SelectedProfile.LaunchArguments = value ?? "";
            _service.Save();
            Raise();
            Raise(nameof(CommandPreview));
        }
    }

    public IReadOnlyList<Choice<string>> RenderingDrivers { get; } =
        GamePlatform.Current.RenderingDrivers.Select(d => new Choice<string>(d.Value, d.Label)).ToList();

    public Choice<string>? RenderingDriver
    {
        get => RenderingDrivers.FirstOrDefault(d => d.Value == (SelectedProfile?.RenderingDriver ?? GamePlatform.Current.DefaultRenderingDriver)) ?? RenderingDrivers[0];
        set
        {
            if (SelectedProfile == null || value == null || SelectedProfile.RenderingDriver == value.Value) return;
            SelectedProfile.RenderingDriver = value.Value;
            _service.Save();
            Raise();
            Raise(nameof(CommandPreview));
        }
    }

    /// <summary>The exact command line the launch button will run.</summary>
    public string CommandPreview =>
        SelectedProfile != null && ProfileGame is { } game ? GameLauncher.CommandLine(SelectedProfile, game) : "（还没有选择游戏）";

    public string ProfileSummary
    {
        get
        {
            var profile = SelectedProfile;
            if (profile == null) return "";
            var game = ProfileGame;
            string gameText = game == null ? "未选择游戏" : $"{game.Name}（{game.Version ?? "未知版本"}，{game.SourceLabel}）";
            return $"{gameText}，启用 {profile.EnabledMods.Count} 个 MOD";
        }
    }

    public bool HasIssues => Issues.Count > 0;

    public GameRecord? SelectedGame
    {
        get => _selectedGame;
        set => Set(ref _selectedGame, value);
    }

    public ModRow? SelectedMod
    {
        get => _selectedMod;
        set => Set(ref _selectedMod, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => Set(ref _isBusy, value);
    }

    public string BusyText
    {
        get => _busyText;
        private set => Set(ref _busyText, value);
    }

    public double Progress
    {
        get => _progress;
        private set => Set(ref _progress, value);
    }

    public string Log
    {
        get => _log;
        private set => Set(ref _log, value);
    }

    public string UnmanagedModsText
    {
        get => _unmanagedModsText;
        private set => Set(ref _unmanagedModsText, value);
    }

    internal void OnModToggled(ModRow row, bool enabled)
    {
        if (SelectedProfile == null) return;
        _service.SetModEnabled(SelectedProfile, row.Id, enabled);
        if (enabled) EnableMissingDependencies(row);
        RefreshModStates();
        RefreshProfileDetails();
    }

    private void EnableMissingDependencies(ModRow row)
    {
        var profile = SelectedProfile!;
        var missing = row.Mod.Manifest.Dependencies
            .Where(d => !profile.EnabledMods.Contains(d.Id, StringComparer.OrdinalIgnoreCase))
            .Select(d => Mods.FirstOrDefault(m => m.Id.Equals(d.Id, StringComparison.OrdinalIgnoreCase)))
            .OfType<ModRow>()
            .ToList();
        if (missing.Count == 0) return;
        if (!Dialogs.Confirm($"“{row.Name}”需要这些前置 MOD：{string.Join("、", missing.Select(m => m.Name))}。\n要一起启用并排在它前面吗？")) return;
        int index = profile.EnabledMods.FindIndex(id => id.Equals(row.Id, StringComparison.OrdinalIgnoreCase));
        foreach (var dependency in missing)
        {
            profile.EnabledMods.Insert(index++, dependency.Id);
        }
        _service.Save();
    }

    private async void Launch()
    {
        var profile = SelectedProfile;
        if (profile == null) return;
        if (!await Saves.BeforeLaunchAsync(profile) || !OfferModSaveTransfer(profile))
        {
            AppendLog("已取消启动。");
            return;
        }
        try
        {
            var report = _service.Launch(profile);
            foreach (string line in report.Log) AppendLog(line);
            foreach (var warning in report.Warnings) AppendLog(warning.ToString());
            Saves.AfterLaunch(profile);
            OnSavesChanged();
        }
        catch (LaunchBlockedException blocked)
        {
            AppendLog("没有启动：" + string.Join("；", blocked.Reasons));
            Dialogs.Error("无法启动：\n\n" + string.Join("\n", blocked.Reasons));
        }
        catch (Exception exception)
        {
            AppendLog("启动失败：" + exception.Message);
            Dialogs.Error("启动失败：" + exception.Message);
        }
        RefreshProfileDetails();
    }

    private void AddProfile(bool copy)
    {
        string? name = Dialogs.Prompt("新启动配置的名称：", copy && SelectedProfile != null ? SelectedProfile.Name + " 副本" : "新配置");
        if (name == null) return;
        var profile = _service.CreateProfile(name, copy ? SelectedProfile : null);
        Profiles.Add(profile);
        SelectedProfile = profile;
    }

    private void RenameProfile()
    {
        var profile = SelectedProfile!;
        string? name = Dialogs.Prompt("新名称：", profile.Name);
        if (name == null) return;
        profile.Name = name;
        _service.Save();
        ReplaceInCollection(Profiles, profile);
        SelectedProfile = profile;
    }

    private void DeleteProfile()
    {
        var profile = SelectedProfile!;
        if (!Dialogs.Confirm($"删除启动配置“{profile.Name}”？MOD 库和游戏文件不受影响。")) return;
        _service.DeleteProfile(profile);
        Profiles.Remove(profile);
        SelectedProfile = _service.SelectedProfile;
    }

    private void FindSteam()
    {
        if (_service.Steam.SteamRoot == null)
        {
            Dialogs.Info("没有找到 Steam。可以用“添加文件夹”手动选择游戏目录。");
            return;
        }
        int added = _service.AddSteamGames();
        ReloadGames();
        if (added > 0) AppendLog($"找到并添加了 {added} 个 Steam 版游戏。");
        else Dialogs.Info("Steam 库里没有找到新的《杀戮尖塔 2》。如果装在别处，请用“添加文件夹”。");
    }

    private void AddFolder()
    {
        string? folder = Dialogs.PickFolder($"选择游戏文件夹（包含 {(GamePlatform.Current.IsMac ? GameConstants.MacAppName : GameConstants.ExeName)}）");
        if (folder == null) return;
        try
        {
            var record = _service.AddGame(_service.Games.FromFolder(folder));
            ReloadGames();
            AppendLog($"已添加：{record.Name}");
        }
        catch (GameImportException exception)
        {
            Dialogs.Error("这个文件夹不能用：\n\n" + exception.Message);
        }
    }

    private async void ImportGameZip()
    {
        string? zip = Dialogs.PickZip("选择电脑版游戏压缩包");
        if (zip == null) return;
        var progress = new Progress<double>(p => Progress = p * 100);
        await RunBusy("正在解压游戏…", () =>
        {
            var record = _service.Games.ImportZip(zip, progress: progress);
            Dialogs.OnUiThread(() =>
            {
                _service.AddGame(record);
                ReloadGames();
                AppendLog($"已导入：{record.Name} → {record.Directory}");
            });
        });
    }

    private void RenameGame()
    {
        var game = SelectedGame!;
        string? name = Dialogs.Prompt("新名称：", game.Name);
        if (name == null) return;
        game.Name = name;
        _service.Save();
        ReloadGames();
    }

    private void RemoveGame()
    {
        var game = SelectedGame!;
        bool deleteFiles = false;
        if (game.Source is GameSource.Imported or GameSource.Downloaded)
        {
            bool? answer = Dialogs.YesNoCancel(
                $"从列表移除“{game.Name}”。\n\n同时删除启动器导入的游戏文件吗？\n{game.Directory}\n\n是：删除文件　否：只从列表移除");
            if (answer == null) return;
            deleteFiles = answer.Value;
        }
        else if (!Dialogs.Confirm($"从列表移除“{game.Name}”？\n文件不会被删除。"))
        {
            return;
        }
        try
        {
            _service.RemoveGame(game, deleteFiles);
        }
        catch (Exception exception)
        {
            Dialogs.Error("移除失败：" + exception.Message);
        }
        ReloadGames();
    }

    private async void ImportMod(string? source)
    {
        if (source == null) return;
        ModImportResult? result = null;
        await RunBusy("正在导入 MOD…", () => result = _service.Mods.Import(source, replaceExisting: false));
        if (result == null) return;
        if (result.SkippedExisting.Count > 0
            && Dialogs.Confirm($"MOD 库里已经有：{string.Join("、", result.SkippedExisting.Select(m => $"{m.Name} {m.Version}"))}。\n要用新导入的版本替换吗？"))
        {
            ModImportResult? replaced = null;
            await RunBusy("正在替换 MOD…", () => replaced = _service.Mods.Import(source, replaceExisting: true));
            if (replaced != null) result = replaced;
        }
        foreach (var manifest in result.Imported) AppendLog($"已导入 MOD：{manifest.Name} {manifest.Version}");
        RefreshMods();
        RefreshProfileDetails();
    }

    private void DeleteMod()
    {
        var row = SelectedMod!;
        if (!Dialogs.Confirm($"从 MOD 库删除“{row.Name}”？所有启动配置里都会取消启用它。")) return;
        _service.DeleteMod(row.Id);
        AppendLog($"已删除 MOD：{row.Name}");
        RefreshMods();
        RefreshProfileDetails();
    }

    private void MoveMod(int delta)
    {
        var row = SelectedMod;
        if (row == null || SelectedProfile == null) return;
        _service.MoveMod(SelectedProfile, row.Id, delta);
        RefreshModStates();
        RefreshProfileDetails();
    }

    private async Task RunBusy(string text, Action work)
    {
        IsBusy = true;
        BusyText = text;
        Progress = 0;
        try
        {
            await Task.Run(work);
        }
        catch (Exception exception)
        {
            Dialogs.Error(exception.Message);
            AppendLog("失败：" + exception.Message);
        }
        finally
        {
            IsBusy = false;
            BusyText = "";
            Progress = 0;
        }
    }

    private void ReloadGames()
    {
        Games.Clear();
        foreach (var game in _service.State.Games) Games.Add(game);
        RaiseProfileFields();
        RefreshProfileDetails();
    }

    private void RefreshMods()
    {
        Mods.Clear();
        var profile = SelectedProfile;
        foreach (var mod in _service.Mods.List())
        {
            int index = profile?.EnabledMods.FindIndex(id => id.Equals(mod.Id, StringComparison.OrdinalIgnoreCase)) ?? -1;
            Mods.Add(new ModRow(this, mod, index >= 0, index >= 0 ? index : null)
            {
                Source = _service.ModSources.Get(mod.Id)?.Label ?? "手动导入",
            });
        }
        SortMods();
    }

    private void RefreshModStates()
    {
        var profile = SelectedProfile;
        foreach (var row in Mods)
        {
            int index = profile?.EnabledMods.FindIndex(id => id.Equals(row.Id, StringComparison.OrdinalIgnoreCase)) ?? -1;
            row.Update(index >= 0, index >= 0 ? index : null);
        }
        var selected = SelectedMod;
        SortMods();
        SelectedMod = selected;
    }

    /// <summary>Enabled MODs first in load order, then the rest by name.</summary>
    private void SortMods()
    {
        var profile = SelectedProfile;
        var sorted = Mods
            .OrderBy(m => profile?.EnabledMods.FindIndex(id => id.Equals(m.Id, StringComparison.OrdinalIgnoreCase)) is int i && i >= 0 ? i : int.MaxValue)
            .ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        for (int i = 0; i < sorted.Count; i++)
        {
            int current = Mods.IndexOf(sorted[i]);
            if (current != i) Mods.Move(current, i);
        }
    }

    private void RefreshProfileDetails()
    {
        Issues.Clear();
        if (SelectedProfile != null)
        {
            foreach (var issue in _service.Validate(SelectedProfile)) Issues.Add(issue.ToString());
        }
        var game = ProfileGame;
        var unmanaged = game != null && System.IO.Directory.Exists(game.Directory) ? ModDeployer.ListUnmanaged(game.Directory) : [];
        UnmanagedModsText = unmanaged.Count == 0
            ? ""
            : $"游戏的 mods 文件夹里还有 {unmanaged.Count} 个手动安装的 MOD（{string.Join("、", unmanaged.Select(m => m.Name))}）。启动器不会改动它们，它们会和配置里的 MOD 一起加载。";
        Raise(nameof(HasIssues));
        Raise(nameof(ProfileSummary));
        RefreshStats();
        Wizard?.RefreshGames();
    }

    private void RaiseProfileFields()
    {
        Raise(nameof(ProfileGame));
        Raise(nameof(LaunchArguments));
        Raise(nameof(RenderingDriver));
        Raise(nameof(IsolatedSaves));
        Raise(nameof(CommandPreview));
        Raise(nameof(ProfileSummary));
    }

    /// <summary>
    /// The game keeps separate progress whenever any MOD is loaded. When this launch switches to the side that has no
    /// saves yet while the other side has some, offer to copy them over. Returns false to cancel the launch.
    /// </summary>
    private bool OfferModSaveTransfer(LaunchProfile profile)
    {
        try
        {
            var snapshots = _service.SavesOf(profile).Snapshots();
            var (normal, modded) = snapshots.ProfileCounts();
            bool usesMods = profile.EnabledMods.Count > 0;
            int source = usesMods ? normal : modded, target = usesMods ? modded : normal;
            if (source == 0 || target > 0) return true;
            string message = usesMods
                ? "这个配置启用了 MOD。游戏只要加载了任何 MOD（包括启动器自带的联机、工具 MOD），就会改用另一套“MOD 存档”（modded 文件夹），而这套存档现在是空的，进游戏会像新玩家一样。\n\n是：把现在的一般存档复制一份到 MOD 存档（会先拍快照）\n否：不复制，直接启动\n取消：不启动"
                : "这个配置没有启用 MOD，游戏会使用“一般存档”，但一般存档现在是空的，你的进度都在 MOD 存档（modded 文件夹）里。\n\n是：把 MOD 存档复制一份到一般存档（会先拍快照）\n否：不复制，直接启动\n取消：不启动";
            switch (Dialogs.Ask(message))
            {
                case null:
                    return false;
                case true:
                    int count = snapshots.TransferProfiles(fromModded: !usesMods);
                    AppendLog($"已把 {count} 个存档栏位从{(usesMods ? "一般存档" : "MOD 存档")}复制到{(usesMods ? "MOD 存档" : "一般存档")}。");
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppendLog("检查 MOD 存档时出错：" + ex.Message);
        }
        return true;
    }

    private void AutoFix()
    {
        if (SelectedProfile == null) return;
        var changes = _service.AutoFixProfile(SelectedProfile);
        if (changes.Count == 0)
        {
            Dialogs.Info("没有可以自动修复的问题。剩下的问题（例如 MOD 库里缺少前置、文件损坏、游戏版本太低）需要手动处理。");
            return;
        }
        foreach (string change in changes) AppendLog("自动修复：" + change);
        RefreshMods();
        RefreshProfileDetails();
    }

    private void UnlockAll()
    {
        var profile = SelectedProfile;
        if (profile == null) return;
        var saves = _service.SavesOf(profile);
        if (!Dialogs.Confirm($"给“{profile.Name}”（{saves.Label}）全部解锁吗？\n\n会解锁全部角色、卡牌、遗物、药水、事件、怪物图鉴、纪元和进阶等级，用的是游戏自带的开发者命令。下次用这个配置启动、进入主菜单时生效，进行中的冒险不受影响。\n\n解锁前会先拍一个存档快照，不满意可以在“存档”页恢复。")) return;
        try
        {
            foreach (string line in _service.RequestUnlockAll(profile)) AppendLog(line);
            RefreshMods();
            RefreshProfileDetails();
            Saves.Refresh();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Dialogs.Error(ex.Message);
        }
    }

    private void OnModsInstalled()
    {
        RefreshMods();
        RefreshProfileDetails();
    }

    private void OnGameDownloaded(GameRecord record)
    {
        _service.AddGame(record);
        ReloadGames();
    }

    private void AppendLog(string line)
    {
        Log += $"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}";
    }

    private static void ReplaceInCollection<T>(ObservableCollection<T> collection, T item)
    {
        int index = collection.IndexOf(item);
        if (index < 0) return;
        collection.RemoveAt(index);
        collection.Insert(index, item);
    }
}
