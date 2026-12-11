using System.IO;
using Sts2Launcher.Core;
using Sts2Launcher.Core.Lan;
using Sts2LauncherBigRoom;
using Sts2LauncherLan;

namespace Sts2Launcher.App;

/// <summary>The LAN tab: options for the built-in multiplayer MODs, saved to their settings file in the game's user folder.</summary>
public sealed class LanViewModel : ObservableObject
{
    private readonly LauncherService _service;
    private readonly Action<string> _log;
    private string _playerName = "";
    private string _compatibilityNames = "";
    private ulong? _randomPeerId;
    private int _maxPlayers = RoomSize.Default;

    public LanViewModel(LauncherService service, Action<string> log)
    {
        _service = service;
        _log = log;
        SaveCommand = new RelayCommand(Save);
        ReloadCommand = new RelayCommand(Reload);
        Reload();
    }

    public RelayCommand SaveCommand { get; }
    public RelayCommand ReloadCommand { get; }

    public string PlayerName
    {
        get => _playerName;
        set
        {
            if (Set(ref _playerName, value)) Raise(nameof(PeerIdText));
        }
    }

    /// <summary>One MOD name per line.</summary>
    public string CompatibilityNames
    {
        get => _compatibilityNames;
        set => Set(ref _compatibilityNames, value);
    }

    public IReadOnlyList<int> MaxPlayerChoices { get; } = Enumerable.Range(RoomSize.Min, RoomSize.Max - RoomSize.Min + 1).ToList();

    public int MaxPlayers
    {
        get => _maxPlayers;
        set => Set(ref _maxPlayers, value);
    }

    public string PeerIdText
    {
        get
        {
            ulong? id = LanIdentity.PeerIdFor(PlayerName) ?? _randomPeerId;
            string source = LanIdentity.NormalizeName(PlayerName).Length > 0
                ? "由玩家名称决定：在任何设备上（包括安卓启动器的“自定义玩家 ID”）填同样的名称，就是同一个玩家。"
                : "随机生成，固定在这台电脑上。";
            return id == null
                ? "联机编号：第一次进入“加入”页面时生成。" + source
                : $"联机编号：{id}（其他人看到的是“玩家 {id % 10000:0000}”）。{source}";
        }
    }

    private void Reload()
    {
        var file = _service.LanSettings();
        _randomPeerId = file.RandomPeerId;
        PlayerName = file.PlayerName;
        CompatibilityNames = string.Join(Environment.NewLine, file.CompatibilityModNames);
        MaxPlayers = file.MaxPlayers;
        Raise(nameof(PeerIdText));
    }

    private void Save()
    {
        try
        {
            var file = _service.LanSettings();
            file.PlayerName = PlayerName;
            file.CompatibilityModNames = CompatibilityNames
                .Split(['\r', '\n', ',', '，'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
            file.MaxPlayers = MaxPlayers;
            file.Save();
            Reload();
            _log($"已保存联机设置：{file.FilePath}。下次进入游戏时生效。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Error("保存联机设置失败：" + ex.Message);
        }
    }
}
