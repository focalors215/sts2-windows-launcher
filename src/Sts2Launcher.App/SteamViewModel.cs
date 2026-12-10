using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using Sts2Launcher.Core;
using Sts2Launcher.Core.State;
using Sts2Launcher.Core.Steam;
using Sts2Launcher.Core.Steam.Cloud;

namespace Sts2Launcher.App;

/// <summary>The Steam tab: sign-in, downloading game versions and cloud saves.</summary>
public sealed class SteamViewModel : ObservableObject
{
    private readonly LauncherService _launcher;
    private readonly SteamService _steam;
    private readonly Action<GameRecord> _gameAdded;
    private readonly Action<string> _log;
    private SteamAppInfo? _appInfo;
    private CancellationTokenSource? _cts;
    private bool _isWorking;
    private string _workText = "";
    private double _progress;
    private bool _progressKnown;
    private string _status = "未登录";
    private SteamBranch? _selectedBranch;
    private string _manifestIdText = "";
    private bool _includeSettings;
    private string _cloudSummary = "";

    public SteamViewModel(LauncherService launcher, SteamService steam, Action<GameRecord> gameAdded, Action<string> log)
    {
        _launcher = launcher;
        _steam = steam;
        _gameAdded = gameAdded;
        _log = log;
        _steam.StateChanged += message => Application.Current.Dispatcher.InvokeAsync(() =>
        {
            _log(message);
            RefreshStatus();
        });

        LoginCommand = new RelayCommand(Login, () => !IsWorking);
        QrLoginCommand = new RelayCommand(QrLogin, () => !IsWorking);
        LogoutCommand = new RelayCommand(Logout, () => !IsWorking && (IsLoggedOn || _steam.HasSavedLogin));
        ReconnectCommand = new RelayCommand(() => _ = Resume(), () => !IsWorking && !IsLoggedOn && _steam.HasSavedLogin);
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsWorking);
        LoadBranchesCommand = new RelayCommand(LoadBranches, () => !IsWorking && IsLoggedOn);
        DownloadCommand = new RelayCommand(Download, () => !IsWorking && IsLoggedOn && (SelectedBranch != null || ManifestIdText.Length > 0));
        CompareCommand = new RelayCommand(Compare, () => !IsWorking && IsLoggedOn);
        PullCommand = new RelayCommand(() => Sync(pull: true), () => !IsWorking && IsLoggedOn);
        PushCommand = new RelayCommand(() => Sync(pull: false), () => !IsWorking && IsLoggedOn);
        OpenSaveFolderCommand = new RelayCommand(OpenSaveFolder);
        OpenBackupFolderCommand = new RelayCommand(OpenBackupFolder, () => IsLoggedOn);

        if (_steam.HasSavedLogin) _ = Resume();
    }

    public ObservableCollection<SteamBranch> Branches { get; } = [];
    public ObservableCollection<CloudFileStatus> CloudFiles { get; } = [];

    public RelayCommand LoginCommand { get; }
    public RelayCommand QrLoginCommand { get; }
    public RelayCommand LogoutCommand { get; }
    public RelayCommand ReconnectCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand LoadBranchesCommand { get; }
    public RelayCommand DownloadCommand { get; }
    public RelayCommand CompareCommand { get; }
    public RelayCommand PullCommand { get; }
    public RelayCommand PushCommand { get; }
    public RelayCommand OpenSaveFolderCommand { get; }
    public RelayCommand OpenBackupFolderCommand { get; }

    public bool IsLoggedOn => _steam.IsLoggedOn;

    public string Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    public bool IsWorking
    {
        get => _isWorking;
        private set => Set(ref _isWorking, value);
    }

    public string WorkText
    {
        get => _workText;
        private set => Set(ref _workText, value);
    }

    public double Progress
    {
        get => _progress;
        private set => Set(ref _progress, value);
    }

    public bool ProgressUnknown
    {
        get => !_progressKnown;
    }

    public SteamBranch? SelectedBranch
    {
        get => _selectedBranch;
        set => Set(ref _selectedBranch, value);
    }

    /// <summary>Optional exact manifest ID, to download an older version (find IDs on SteamDB, depot 2868841).</summary>
    public string ManifestIdText
    {
        get => _manifestIdText;
        set => Set(ref _manifestIdText, (value ?? "").Trim());
    }

    public bool IncludeSettings
    {
        get => _includeSettings;
        set => Set(ref _includeSettings, value);
    }

    public string CloudSummary
    {
        get => _cloudSummary;
        private set => Set(ref _cloudSummary, value);
    }

    public string SaveFolder => _launcher.SelectedSaves().Folder;

    public string SaveLabel => $"当前配置使用{_launcher.SelectedSaves().Label}。云存档会和它比较、同步。";

    public void OnProfileChanged()
    {
        CloudFiles.Clear();
        CloudSummary = "";
        Raise(nameof(SaveFolder));
        Raise(nameof(SaveLabel));
    }

    private async Task Resume()
    {
        await Work("正在用保存的凭据登录 Steam…", async ct =>
        {
            bool ok = await _steam.ResumeAsync(ct);
            _log(ok ? $"已登录 Steam：{_steam.AccountName}" : "保存的 Steam 登录已失效，请重新登录。");
        });
    }

    private async void Login()
    {
        var credentials = SteamDialogs.AskCredentials(_steam.SavedAccountName);
        if (credentials is not { } c) return;
        await Work("正在登录 Steam…", async ct =>
        {
            var guard = new SteamDialogs.GuardPrompt(text => Application.Current.Dispatcher.InvokeAsync(() => WorkText = text));
            await _steam.LogOnWithPasswordAsync(c.Account, c.Password, guard, ct);
            _log($"已登录 Steam：{_steam.AccountName}");
        });
    }

    private async void QrLogin()
    {
        await Work("等待扫码…", async ct =>
        {
            var window = new SteamDialogs.QrWindow(_cts!);
            window.Show();
            try
            {
                await _steam.LogOnWithQrAsync(window.SetChallenge, ct);
                _log($"已登录 Steam：{_steam.AccountName}");
            }
            finally
            {
                window.Close();
            }
        });
    }

    private async void Logout()
    {
        if (!Dialogs.Confirm("退出 Steam 登录，并删除本机保存的登录凭据？")) return;
        await _steam.SignOutAsync();
        Branches.Clear();
        CloudFiles.Clear();
        CloudSummary = "";
        _appInfo = null;
        _log("已退出 Steam 登录。");
        RefreshStatus();
    }

    private async void LoadBranches()
    {
        await Work("正在读取游戏版本…", async ct =>
        {
            _appInfo = await _steam.Downloader().GetAppInfoAsync(ct);
            Branches.Clear();
            foreach (var branch in _appInfo.Branches) Branches.Add(branch);
            SelectedBranch = Branches.FirstOrDefault();
        });
    }

    private async void Download()
    {
        ulong? manifestId = null;
        if (ManifestIdText.Length > 0)
        {
            if (!ulong.TryParse(ManifestIdText, out ulong parsed))
            {
                Dialogs.Error("清单 ID 应该是一串数字。");
                return;
            }
            manifestId = parsed;
        }
        string branch = manifestId != null ? "public" : SelectedBranch?.Name ?? "public";

        await Work("正在准备下载…", async ct =>
        {
            var downloader = _steam.Downloader();
            _appInfo ??= await downloader.GetAppInfoAsync(ct);
            var progress = new Progress<DownloadProgress>(p =>
            {
                _progressKnown = p.BytesTotal > 0;
                Raise(nameof(ProgressUnknown));
                Progress = p.Fraction * 100;
                WorkText = p.BytesTotal > 0
                    ? $"{p.Stage} {GameDownloader.FormatSize(p.BytesDone)} / {GameDownloader.FormatSize(p.BytesTotal)}（{p.FilesDone}/{p.FilesTotal} 个文件）"
                    : p.Stage;
            });
            string dir = await downloader.DownloadAsync(_appInfo, branch, manifestId, progress, ct);
            var record = await Task.Run(() => _launcher.Games.FromDownload(dir, branch), ct);
            _gameAdded(record);
            _log($"下载完成：{record.Name}（{dir}）");
            Dialogs.Info($"下载完成，已添加到游戏列表：{record.Name}");
        });
    }

    private async void Compare()
    {
        await Work("正在比较本地和云端存档…", async ct =>
        {
            var rows = await _steam.CloudSync(IncludeSettings, _launcher.SelectedSaves()).CompareAsync(ct);
            ShowCloud(rows);
        });
    }

    private async void Sync(bool pull)
    {
        string verb = pull ? "下载云存档" : "上传本地存档";
        if (new Sts2Launcher.Core.Launch.SystemLaunchEnvironment().IsGameRunning())
        {
            Dialogs.Error($"游戏正在运行。请先退出游戏再{verb}。");
            return;
        }
        await Work($"正在{verb}…", async ct =>
        {
            var sync = _steam.CloudSync(IncludeSettings, _launcher.SelectedSaves());
            var progress = new Progress<string>(text => WorkText = text);
            CloudSyncResult result;
            try
            {
                result = pull ? await sync.PullAsync(false, progress, ct) : await sync.PushAsync(false, progress, ct);
            }
            catch (CloudConflictException conflict)
            {
                string side = pull ? "用云端覆盖本地（本地会先备份）" : "用本地覆盖云端";
                if (!Dialogs.Confirm($"{conflict.Message}\n\n要{side}吗？")) return;
                result = pull ? await sync.PullAsync(true, progress, ct) : await sync.PushAsync(true, progress, ct);
            }
            _log($"{verb}：{result}");
            ShowCloud(await sync.CompareAsync(ct));
        });
    }

    private void ShowCloud(IReadOnlyList<CloudFileStatus> rows)
    {
        CloudFiles.Clear();
        foreach (var row in rows) CloudFiles.Add(row);
        int different = rows.Count(r => r.State != CloudFileState.Same);
        CloudSummary = rows.Count == 0
            ? "云端和本地都没有存档。"
            : different == 0 ? $"共 {rows.Count} 个文件，全部一致。" : $"共 {rows.Count} 个文件，{different} 个不一致。";
        Raise(nameof(SaveFolder));
    }

    private void OpenSaveFolder()
    {
        string folder = _launcher.SelectedSaves().Folder;
        Directory.CreateDirectory(folder);
        Dialogs.OpenFolder(folder);
    }

    private void OpenBackupFolder()
    {
        string folder = _steam.CloudSync(IncludeSettings, _launcher.SelectedSaves()).BackupDir;
        Directory.CreateDirectory(folder);
        Dialogs.OpenFolder(folder);
    }

    private async Task Work(string text, Func<CancellationToken, Task> work)
    {
        using var cts = new CancellationTokenSource();
        _cts = cts;
        IsWorking = true;
        WorkText = text;
        Progress = 0;
        _progressKnown = false;
        Raise(nameof(ProgressUnknown));
        try
        {
            await work(cts.Token);
        }
        catch (OperationCanceledException)
        {
            _log("已取消。");
        }
        catch (Exception exception)
        {
            _log("失败：" + exception.Message);
            Dialogs.Error(exception.Message);
        }
        finally
        {
            _cts = null;
            IsWorking = false;
            WorkText = "";
            Progress = 0;
            RefreshStatus();
        }
    }

    private void RefreshStatus()
    {
        Status = _steam.IsLoggedOn
            ? $"已登录：{_steam.AccountName}（SteamID {_steam.SteamId64}）"
            : _steam.HasSavedLogin ? $"未连接（已保存 {_steam.SavedAccountName} 的登录，可重新连接）" : "未登录";
        Raise(nameof(IsLoggedOn));
        Raise(nameof(SaveFolder));
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }
}
