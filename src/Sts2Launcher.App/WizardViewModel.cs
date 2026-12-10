using Sts2Launcher.Core;

namespace Sts2Launcher.App;

/// <summary>
/// The first-run guide: a few pages shown over the main window the first time the launcher starts. Each page points at
/// existing commands of <see cref="MainViewModel"/>; nothing here changes state except the player name and the done flag.
/// </summary>
public sealed class WizardViewModel : ObservableObject
{
    public static readonly string[] Titles = ["欢迎", "游戏", "存档与 MOD", "联机", "完成"];

    private readonly LauncherService _service;
    private readonly MainViewModel _main;
    private bool _isOpen;
    private int _step;

    public WizardViewModel(LauncherService service, MainViewModel main)
    {
        _service = service;
        _main = main;
        NextCommand = new RelayCommand(Next);
        BackCommand = new RelayCommand(() => Step--, () => Step > 0);
        SkipCommand = new RelayCommand(Finish);
        OpenCommand = new RelayCommand(() => { Step = 0; IsOpen = true; });
        _isOpen = !service.State.FirstRunDone;
    }

    public RelayCommand NextCommand { get; }
    public RelayCommand BackCommand { get; }
    public RelayCommand SkipCommand { get; }
    public RelayCommand OpenCommand { get; }

    public MainViewModel Main => _main;

    public bool IsOpen
    {
        get => _isOpen;
        private set => Set(ref _isOpen, value);
    }

    public int Step
    {
        get => _step;
        private set
        {
            if (!Set(ref _step, Math.Clamp(value, 0, Titles.Length - 1))) return;
            Raise(nameof(StepTitle));
            Raise(nameof(StepText));
            Raise(nameof(NextText));
            Raise(nameof(IsLastStep));
            if (_step == 1) Raise(nameof(GamesText));
        }
    }

    public string StepTitle => Titles[Step];
    public string StepText => $"第 {Step + 1} 步，共 {Titles.Length} 步";
    public string NextText => IsLastStep ? "开始使用" : "下一步";
    public bool IsLastStep => Step == Titles.Length - 1;

    public string GamesText => _service.State.Games.Count == 0
        ? "还没有找到游戏。可以自动查找 Steam 版、选择游戏文件夹、导入电脑版压缩包，或者登录 Steam 后直接下载。"
        : $"已经有 {_service.State.Games.Count} 个游戏：{string.Join("、", _service.State.Games.Select(g => $"{g.Name} {g.Version}"))}。可以直接下一步。";

    public void RefreshGames() => Raise(nameof(GamesText));

    private void Next()
    {
        if (Step == 3) _main.Lan.SaveCommand.Execute(null);
        if (IsLastStep) Finish();
        else Step++;
    }

    private void Finish()
    {
        _service.State.FirstRunDone = true;
        _service.Save();
        IsOpen = false;
        _main.RefreshStats();
    }
}
