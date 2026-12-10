using Sts2Launcher.Core.Steam;

namespace Sts2Launcher.App;

/// <summary>Shared "one cancellable job at a time, with a progress bar" behaviour for the download tabs.</summary>
public abstract class TaskViewModel : ObservableObject
{
    private CancellationTokenSource? _cts;
    private bool _isWorking;
    private string _workText = "";
    private double _progress;
    private bool _progressKnown;

    protected TaskViewModel(Action<string> log)
    {
        Log = log;
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsWorking);
    }

    protected Action<string> Log { get; }

    public RelayCommand CancelCommand { get; }

    public bool IsWorking
    {
        get => _isWorking;
        private set => Set(ref _isWorking, value);
    }

    public string WorkText
    {
        get => _workText;
        protected set => Set(ref _workText, value);
    }

    public double Progress
    {
        get => _progress;
        private set => Set(ref _progress, value);
    }

    public bool ProgressUnknown => !_progressKnown;

    protected IProgress<DownloadProgress> DownloadProgress() => new Progress<DownloadProgress>(p =>
    {
        _progressKnown = p.BytesTotal > 0;
        Raise(nameof(ProgressUnknown));
        Progress = p.Fraction * 100;
        WorkText = p.BytesTotal > 0
            ? $"{p.Stage} {GameDownloader.FormatSize(p.BytesDone)} / {GameDownloader.FormatSize(p.BytesTotal)}"
            : p.Stage;
    });

    protected async Task Work(string text, Func<CancellationToken, Task> work)
    {
        if (IsWorking) return;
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
            Log("已取消。");
        }
        catch (Exception exception)
        {
            Log("失败：" + exception.Message);
            Dialogs.Error(exception.Message);
        }
        finally
        {
            _cts = null;
            IsWorking = false;
            WorkText = "";
            Progress = 0;
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }
}
