using System.IO;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using Sts2Launcher.Core;
using Sts2Launcher.Core.Llm;
using Sts2Launcher.Core.Logs;
using Sts2Launcher.Core.State;

namespace Sts2Launcher.App;

/// <summary>The logs tab: browse game and launcher logs, and ask an AI service to analyse them with read-only tools.</summary>
public sealed class LogsViewModel : TaskViewModel
{
    private const int MaxViewLines = 3000;
    private readonly LauncherService _service;
    private readonly LlmSettingsStore _ai;
    private LogEntry? _selected;
    private string _filter = "";
    private bool _problemsOnly;
    private string _content = "";
    private string _contentInfo = "";
    private string _question = "";
    private readonly StringBuilder _conversation = new();
    private ChatSession? _chat;

    public LogsViewModel(LauncherService service, LlmSettingsStore ai, Action<string> log) : base(log)
    {
        _service = service;
        _ai = ai;
        RefreshCommand = new RelayCommand(Refresh);
        ReloadCommand = new RelayCommand(LoadSelected, () => Selected != null);
        OpenFileCommand = new RelayCommand(OpenFile, () => Selected != null);
        OpenFolderCommand = new RelayCommand(() => Dialogs.OpenFolder(Core.Launch.GameSettingsFile.DefaultUserDataDir()));
        ConfigureAiCommand = new RelayCommand(ConfigureAi);
        ClearAiKeyCommand = new RelayCommand(() => { _ai.ClearKey(); _chat = null; Raise(nameof(AiStatus)); }, () => _ai.HasKey);
        AskCommand = new RelayCommand(() => _ = Ask(), () => !IsWorking && Question.Trim().Length > 0);
        AnalyzeCommand = new RelayCommand(() => _ = Ask("游戏崩溃了或者出了问题，请分析最近的日志，找出原因并告诉我怎么解决。"), () => !IsWorking);
        NewChatCommand = new RelayCommand(NewChat);
        Refresh();
    }

    public ObservableCollection<LogEntry> Logs { get; } = [];

    public RelayCommand RefreshCommand { get; }
    public RelayCommand ReloadCommand { get; }
    public RelayCommand OpenFileCommand { get; }
    public RelayCommand OpenFolderCommand { get; }
    public RelayCommand ConfigureAiCommand { get; }
    public RelayCommand ClearAiKeyCommand { get; }
    public RelayCommand AskCommand { get; }
    public RelayCommand AnalyzeCommand { get; }
    public RelayCommand NewChatCommand { get; }

    private LogCatalog Catalog => LogCatalog.Default(_service.Paths, _service.State.Games.Select(g => g.Directory));

    public LogEntry? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value)) return;
            LoadSelected();
        }
    }

    public string Filter
    {
        get => _filter;
        set
        {
            if (!Set(ref _filter, value ?? "")) return;
            LoadSelected();
        }
    }

    public bool ProblemsOnly
    {
        get => _problemsOnly;
        set
        {
            if (!Set(ref _problemsOnly, value)) return;
            LoadSelected();
        }
    }

    public string Content
    {
        get => _content;
        private set => Set(ref _content, value);
    }

    public string ContentInfo
    {
        get => _contentInfo;
        private set => Set(ref _contentInfo, value);
    }

    public string Question
    {
        get => _question;
        set => Set(ref _question, value ?? "");
    }

    public string Conversation => _conversation.Length == 0
        ? "可以直接点“分析最近的崩溃”，也可以在下面输入问题，例如：“为什么进游戏就闪退？”“哪个 MOD 加载失败了？”\n\nAI 只能列出、搜索和读取这里列出的日志文件，不能读取其他文件或执行任何操作。"
        : _conversation.ToString();

    public string AiStatus
    {
        get
        {
            var config = _ai.Load();
            return config.Model.Length == 0
                ? "还没有设置 AI 服务。"
                : $"AI 服务：{config.BaseUrl}　模型：{config.Model}" + (_ai.HasKey ? "　（密钥已保存）" : "");
        }
    }

    public void Refresh()
    {
        string? keep = Selected?.Id;
        Logs.Clear();
        foreach (var entry in Catalog.Discover()) Logs.Add(entry);
        _selected = Logs.FirstOrDefault(l => l.Id == keep) ?? Logs.FirstOrDefault();
        Raise(nameof(Selected));
        LoadSelected();
    }

    private void LoadSelected()
    {
        if (Selected is not { } entry)
        {
            Content = "";
            ContentInfo = Logs.Count == 0 ? "没有找到日志。游戏运行过一次之后，日志会出现在这里。" : "";
            return;
        }
        try
        {
            var (lines, _, truncated) = LogCatalog.ReadTail(entry, MaxViewLines, Filter.Trim(), ProblemsOnly);
            Content = string.Join(Environment.NewLine, lines);
            ContentInfo = $"{entry.FullPath}　{entry.SizeText}　{entry.ModifiedText}"
                + (truncated ? $"　（只显示最后 {MaxViewLines} 行）" : "")
                + (lines.Count == 0 && (Filter.Length > 0 || ProblemsOnly) ? "　没有符合条件的行" : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Content = "";
            ContentInfo = "无法读取：" + ex.Message;
        }
    }

    private void OpenFile()
    {
        if (Selected is not { } entry || !File.Exists(entry.FullPath)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{entry.FullPath}\"") { UseShellExecute = false })?.Dispose();
    }

    private void ConfigureAi()
    {
        var result = SettingsDialogs.AskAi(_ai.Load(), _ai.HasKey);
        if (result is not { } r) return;
        _ai.Save(r.Config);
        if (r.NewKey != null) _ai.SaveKey(r.NewKey);
        _chat = null;
        Raise(nameof(AiStatus));
    }

    private void NewChat()
    {
        _chat = null;
        _conversation.Clear();
        Raise(nameof(Conversation));
    }

    private async Task Ask(string? preset = null)
    {
        string question = (preset ?? Question).Trim();
        if (question.Length == 0) return;
        var config = _ai.Load();
        if (config.Model.Length == 0)
        {
            ConfigureAi();
            config = _ai.Load();
            if (config.Model.Length == 0) return;
        }
        await Work("AI 正在分析日志…", async ct =>
        {
            _chat ??= new ChatSession(config, _ai.LoadKey(), new LogTools(Catalog, Selected?.Id));
            Append("你", question);
            if (preset == null) Question = "";
            try
            {
                string answer = await _chat.AskAsync(question, status => WorkText = "AI 正在分析日志… " + status, ct);
                Append("AI", answer);
            }
            catch (LlmException ex)
            {
                Append("错误", ex.Message);
            }
        });
    }

    private void Append(string who, string text)
    {
        if (_conversation.Length > 0) _conversation.AppendLine().AppendLine();
        _conversation.Append('【').Append(who).Append("】").AppendLine().Append(text.Trim());
        Raise(nameof(Conversation));
    }
}
