using System.IO;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using Sts2Launcher.Core;
using Sts2Launcher.Core.Launch;
using Sts2Launcher.Core.Saves;
using Sts2Launcher.Core.State;
using Sts2Launcher.Core.Steam;
using Sts2Launcher.Core.Steam.Cloud;
using Sts2Launcher.Core.WebDav;

namespace Sts2Launcher.App;

/// <summary>The saves tab: local snapshots and WebDAV sync, plus the automatic WebDAV sync around launches.</summary>
public sealed class SavesViewModel : TaskViewModel
{
    private readonly LauncherService _service;
    private readonly WebDavService _webDav;
    private WebDavSettings _settings;
    private SaveSnapshot? _selected;
    private string _cloudSummary = "";
    private bool _watching;

    public SavesViewModel(LauncherService service, WebDavService webDav, Action<string> log) : base(log)
    {
        _service = service;
        _webDav = webDav;
        _settings = webDav.Load();

        TakeSnapshotCommand = new RelayCommand(TakeSnapshot, () => !IsWorking);
        RestoreCommand = new RelayCommand(Restore, () => !IsWorking && Selected != null);
        DeleteCommand = new RelayCommand(Delete, () => !IsWorking && Selected != null);
        RefreshCommand = new RelayCommand(Refresh);
        OpenSnapshotFolderCommand = new RelayCommand(() => OpenFolder(_snapshots.SnapshotDir));
        OpenSaveFolderCommand = new RelayCommand(() => OpenFolder(_snapshots.SaveFolder));
        ExportZipCommand = new RelayCommand(ExportZip, () => !IsWorking);
        ImportZipCommand = new RelayCommand(ImportZip, () => !IsWorking);
        ToModdedCommand = new RelayCommand(() => Transfer(fromModded: false), () => !IsWorking);
        ToNormalCommand = new RelayCommand(() => Transfer(fromModded: true), () => !IsWorking);

        SetPasswordCommand = new RelayCommand(SetPassword);
        ClearPasswordCommand = new RelayCommand(ClearPassword, () => _webDav.HasPassword);
        TestCommand = new RelayCommand(() => _ = Test(), CanUseWebDav);
        CompareCommand = new RelayCommand(() => _ = Compare(), CanUseWebDav);
        PullCommand = new RelayCommand(() => _ = Sync(pull: true), CanUseWebDav);
        PushCommand = new RelayCommand(() => _ = Sync(pull: false), CanUseWebDav);
        Refresh();
    }

    public ObservableCollection<SaveSnapshot> Snapshots { get; } = [];
    public ObservableCollection<CloudFileStatus> CloudFiles { get; } = [];

    public RelayCommand TakeSnapshotCommand { get; }
    public RelayCommand RestoreCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand RefreshCommand { get; }
    public RelayCommand OpenSnapshotFolderCommand { get; }
    public RelayCommand OpenSaveFolderCommand { get; }
    public RelayCommand ExportZipCommand { get; }
    public RelayCommand ImportZipCommand { get; }
    public RelayCommand ToModdedCommand { get; }
    public RelayCommand ToNormalCommand { get; }

    public string ModSavesText
    {
        get
        {
            try
            {
                var (normal, modded) = _snapshots.ProfileCounts();
                return $"一般存档 {normal} 个栏位，MOD 存档 {modded} 个栏位。游戏只要加载了任何 MOD 就用 MOD 存档（modded 文件夹），两套进度互不相通。";
            }
            catch (IOException)
            {
                return "";
            }
        }
    }
    public RelayCommand SetPasswordCommand { get; }
    public RelayCommand ClearPasswordCommand { get; }
    public RelayCommand TestCommand { get; }
    public RelayCommand CompareCommand { get; }
    public RelayCommand PullCommand { get; }
    public RelayCommand PushCommand { get; }

    /// <summary>The selected profile's saves; looked up each time because switching profiles or launching moves them.</summary>
    private SaveTarget Target => _service.SelectedSaves();

    private SaveSnapshots _snapshots => Target.Snapshots();

    public string SaveFolder => Target.Folder;

    public string SaveLabel => $"当前配置使用{Target.Label}。" + (Target.IsShared ? "" : $"WebDAV 上的同步名称是“{WebDavRemote.SanitizeSlot(_settings.Slot)}{Target.RemoteSlotSuffix}”。");

    /// <summary>Call when the selected profile or its save mode changes.</summary>
    public void OnProfileChanged()
    {
        Raise(nameof(SaveFolder));
        Raise(nameof(SaveLabel));
        Raise(nameof(RemoteFolderText));
        CloudFiles.Clear();
        CloudSummary = "";
        Refresh();
    }

    public SaveSnapshot? Selected
    {
        get => _selected;
        set => Set(ref _selected, value);
    }

    public IReadOnlyList<int> RetentionChoices { get; } = [1, 3, 5, 10, 20, 50];

    public int Retention
    {
        get => _snapshots.Retention;
        set
        {
            if (value == _snapshots.Retention) return;
            if (value < Snapshots.Count && !Dialogs.Confirm($"只保留最近 {value} 个快照，更早的 {Snapshots.Count - value} 个会被删除。继续吗？"))
            {
                Raise();
                return;
            }
            _snapshots.Retention = value;
            Raise();
            Refresh();
        }
    }

    // ----- WebDAV settings (saved as soon as they change) -----

    public IReadOnlyList<Choice<WebDavMode>> Modes { get; } =
    [
        new(WebDavMode.Off, "关闭"),
        new(WebDavMode.Manual, "手动同步"),
        new(WebDavMode.PullOnLaunch, "启动游戏前自动下载"),
        new(WebDavMode.FullAuto, "全自动：启动前下载，退出游戏后上传"),
    ];

    public Choice<WebDavMode> Mode
    {
        get => Modes.First(m => m.Value == _settings.Mode);
        set
        {
            if (value == null || value.Value == _settings.Mode) return;
            _settings.Mode = value.Value;
            SaveSettings();
        }
    }

    public string Url
    {
        get => _settings.Url;
        set
        {
            if (value == _settings.Url) return;
            _settings.Url = value.Trim();
            SaveSettings();
            Raise(nameof(UrlWarning));
        }
    }

    public string UrlWarning => _settings.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        ? "注意：http:// 地址不加密，密码和存档会以明文传输。建议使用 https://。"
        : "";

    public string Username
    {
        get => _settings.Username;
        set
        {
            if (value == _settings.Username) return;
            _settings.Username = value.Trim();
            SaveSettings();
        }
    }

    public string Slot
    {
        get => _settings.Slot;
        set
        {
            if (value == _settings.Slot) return;
            _settings.Slot = value.Trim();
            SaveSettings();
            Raise(nameof(RemoteFolderText));
            Raise(nameof(SaveLabel));
        }
    }

    public string RemoteFolderText => "服务器上的文件夹：" + WebDavRemote.RootFolder + "/" + WebDavRemote.SanitizeSlot(_settings.Slot) + Target.RemoteSlotSuffix + "/";

    public bool IncludeSettings
    {
        get => _settings.IncludeSettings;
        set
        {
            if (value == _settings.IncludeSettings) return;
            _settings.IncludeSettings = value;
            SaveSettings();
        }
    }

    public string PasswordStatus => _webDav.HasPassword ? "密码：已保存（加密）" : "密码：未设置";

    public string CloudSummary
    {
        get => _cloudSummary;
        private set => Set(ref _cloudSummary, value);
    }

    public string LastSyncText =>
        "上次下载：" + (_settings.LastPull?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "无")
        + "    上次上传：" + (_settings.LastPush?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "无");

    private bool CanUseWebDav() => !IsWorking && _webDav.IsConfigured(_settings);

    private void SaveSettings()
    {
        _webDav.Save(_settings);
        Raise(nameof(Mode));
        Raise(nameof(LastSyncText));
    }

    // ----- Snapshots -----

    public void Refresh()
    {
        Raise(nameof(ModSavesText));
        string? keep = Selected?.Id;
        Snapshots.Clear();
        foreach (var s in _snapshots.List()) Snapshots.Add(s);
        Selected = Snapshots.FirstOrDefault(s => s.Id == keep);
        Raise(nameof(Retention));
    }

    private void TakeSnapshot()
    {
        try
        {
            var snapshot = _snapshots.Create(SaveSnapshots.ManualReason, requireFiles: true)!;
            Log($"已创建存档快照：{snapshot.CreatedText}（{snapshot.FileCount} 个文件）");
            Refresh();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Dialogs.Error(ex.Message);
        }
    }

    private void Restore()
    {
        if (Selected is not { } snapshot) return;
        if (!Dialogs.Confirm($"用 {snapshot.CreatedText} 的快照（{snapshot.ReasonText}）替换现在的存档吗？\n\n现在的存档会先自动保存成一个快照，之后可以再恢复回来。")) return;
        try
        {
            _snapshots.Restore(snapshot.Id);
            Log($"已恢复存档快照：{snapshot.CreatedText}");
            Dialogs.Info("存档已恢复。");
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Dialogs.Error("恢复失败，现在的存档没有被改动：\n\n" + ex.Message);
        }
        Refresh();
    }

    private void ExportZip()
    {
        string? target = Dialogs.SaveZip("导出存档", $"sts2-saves-{DateTime.Now:yyyyMMdd-HHmm}.zip");
        if (target == null) return;
        try
        {
            int count = _snapshots.ExportZip(target);
            Log($"已导出 {count} 个存档文件：{target}");
            Dialogs.Info($"已导出 {count} 个文件。\n\n这个 ZIP 可以在另一台电脑的启动器或安卓启动器里“导入存档”。");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Dialogs.Error("导出失败：" + ex.Message);
        }
    }

    private void ImportZip()
    {
        string? source = Dialogs.PickZip("选择要导入的存档 ZIP（本启动器、安卓启动器导出的，或快照）");
        if (source == null) return;
        if (!Dialogs.Confirm($"用这个 ZIP 替换{Target.Label}吗？\n\n{source}\n\n现在的存档会先自动保存成快照，之后可以恢复回来。")) return;
        try
        {
            int count = _snapshots.ImportZip(source);
            Log($"已导入存档（{count} 个文件）：{source}");
            Dialogs.Info("存档已导入。");
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Dialogs.Error("导入失败，现在的存档没有被改动：\n\n" + ex.Message);
        }
        Refresh();
    }

    private void Transfer(bool fromModded)
    {
        string from = fromModded ? "MOD 存档" : "一般存档", to = fromModded ? "一般存档" : "MOD 存档";
        if (!Dialogs.Confirm($"把{from}的所有栏位复制到{to}吗？\n\n{to}里同名的栏位会被覆盖。复制前会先给整个存档文件夹拍快照。")) return;
        try
        {
            int count = _snapshots.TransferProfiles(fromModded);
            Log(count == 0 ? $"{from}里没有存档，没有复制。" : $"已把 {count} 个栏位从{from}复制到{to}。");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Dialogs.Error("转移失败：" + ex.Message);
        }
        Refresh();
    }

    private void Delete()
    {
        if (Selected is not { } snapshot) return;
        if (!Dialogs.Confirm($"删除 {snapshot.CreatedText} 的快照吗？删除后无法恢复。")) return;
        _snapshots.Delete(snapshot.Id);
        Refresh();
    }

    private static void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        Dialogs.OpenFolder(folder);
    }

    // ----- WebDAV -----

    private void SetPassword()
    {
        string? password = SettingsDialogs.AskSecret("WebDAV 密码", "密码",
            "坚果云等服务请填写在网页上生成的“应用密码”，不是登录密码。密码用 Windows 账户加密保存在本机。");
        if (password == null) return;
        _webDav.SavePassword(password);
        Raise(nameof(PasswordStatus));
    }

    private void ClearPassword()
    {
        _webDav.ClearPassword();
        Raise(nameof(PasswordStatus));
    }

    private Task Test() => Work("正在连接 WebDAV…", async ct =>
    {
        using var client = _webDav.Client(_settings);
        await client.TestAsync(ct);
        Log("WebDAV 连接成功：" + client.BaseUrl);
        Dialogs.Info("连接成功。");
    });

    private Task Compare() => Work("正在比较本地和 WebDAV 上的存档…", async ct =>
    {
        var (sync, client) = _webDav.Sync(_settings, Target);
        using (client)
        {
            ShowCloud(await sync.CompareAsync(ct));
        }
    });

    private async Task Sync(bool pull)
    {
        string verb = pull ? "从 WebDAV 下载存档" : "上传存档到 WebDAV";
        if (new SystemLaunchEnvironment().IsGameRunning())
        {
            Dialogs.Error($"游戏正在运行。请先退出游戏再{verb}。");
            return;
        }
        await Work($"正在{verb}…", async ct =>
        {
            var result = await RunSync(pull, force: false, ct);
            if (result == null)
            {
                string side = pull ? "用 WebDAV 上的存档覆盖本地（本地会先保存快照）" : "用本地存档覆盖 WebDAV 上的";
                if (!Dialogs.Confirm($"本地和 WebDAV 上都改过一些文件。\n\n要{side}吗？")) return;
                result = await RunSync(pull, force: true, ct);
            }
            Log($"{verb}：{result}");
        });
    }

    /// <summary>Runs one pull or push. Returns null on a conflict (when not forced).</summary>
    private async Task<CloudSyncResult?> RunSync(bool pull, bool force, CancellationToken ct, LaunchProfile? profile = null)
    {
        var (sync, client) = _webDav.Sync(_settings, profile == null ? Target : _service.SavesOf(profile));
        using (client)
        {
            var progress = new Progress<string>(text => WorkText = text);
            CloudSyncResult result;
            try
            {
                result = pull ? await sync.PullAsync(force, progress, ct) : await sync.PushAsync(force, progress, ct);
            }
            catch (CloudConflictException conflict)
            {
                Log(conflict.Message);
                return null;
            }
            if (pull) _settings.LastPull = DateTimeOffset.Now;
            else _settings.LastPush = DateTimeOffset.Now;
            SaveSettings();
            ShowCloud(await sync.CompareAsync(ct));
            if (pull) Refresh();
            return result;
        }
    }

    private void ShowCloud(IReadOnlyList<CloudFileStatus> rows)
    {
        CloudFiles.Clear();
        foreach (var row in rows) CloudFiles.Add(row);
        int different = rows.Count(r => r.State != CloudFileState.Same);
        CloudSummary = rows.Count == 0
            ? "WebDAV 上和本地都没有存档。"
            : different == 0 ? $"共 {rows.Count} 个文件，全部一致。" : $"共 {rows.Count} 个文件，{different} 个不一致。";
    }

    // ----- Automatic sync around launches -----

    /// <summary>Before a launch: pulls when the mode asks for it. Returns false if the user chose not to launch.</summary>
    public async Task<bool> BeforeLaunchAsync(LaunchProfile profile)
    {
        if (_settings.Mode is not (WebDavMode.PullOnLaunch or WebDavMode.FullAuto) || !_webDav.IsConfigured(_settings)) return true;
        if (new SystemLaunchEnvironment().IsGameRunning()) return true;
        bool launch = true;
        await Work("启动前从 WebDAV 下载存档…", async ct =>
        {
            try
            {
                var result = await RunSync(pull: true, force: false, ct, profile);
                if (result != null)
                {
                    Log("启动前 WebDAV 下载：" + result);
                    return;
                }
                var answer = MessageBox.Show(Application.Current.MainWindow,
                    "本地和 WebDAV 上都改过一些存档。\n\n是：用 WebDAV 上的存档（本地会先保存快照）\n否：保留本地存档，直接启动\n取消：不启动",
                    "杀戮尖塔 2 启动器", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (answer == MessageBoxResult.Yes) Log("启动前 WebDAV 下载：" + await RunSync(pull: true, force: true, ct, profile));
                else launch = answer == MessageBoxResult.No;
            }
            catch (Exception ex) when (ex is WebDavException or IOException or InvalidOperationException)
            {
                Log("启动前 WebDAV 下载失败：" + ex.Message);
                launch = Dialogs.Confirm("从 WebDAV 下载存档失败：\n\n" + ex.Message + "\n\n仍然启动游戏吗？");
            }
        });
        return launch;
    }

    /// <summary>After a launch in full-auto mode: waits for the game to exit, then uploads.</summary>
    public async void AfterLaunch(LaunchProfile profile)
    {
        if (_settings.Mode != WebDavMode.FullAuto || !_webDav.IsConfigured(_settings) || _watching) return;
        _watching = true;
        try
        {
            Process? game = null;
            for (int i = 0; i < 60 && game == null; i++)
            {
                await Task.Delay(1000);
                game = Process.GetProcessesByName(GameConstants.ProcessName).FirstOrDefault();
            }
            if (game == null) return;
            using (game)
            {
                Log("游戏退出后会自动把存档上传到 WebDAV。");
                await game.WaitForExitAsync();
            }
            await Task.Delay(3000);
            await Work("游戏已退出，正在上传存档到 WebDAV…", async ct =>
            {
                var result = await RunSync(pull: false, force: false, ct, profile);
                Log(result == null
                    ? "自动上传没有完成：本地和 WebDAV 上都改过一些文件。请到“存档”页手动选择保留哪一边。"
                    : "退出游戏后自动上传：" + result);
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Log("无法等待游戏退出，没有自动上传：" + ex.Message);
        }
        finally
        {
            _watching = false;
        }
    }
}
