using System.Globalization;

namespace Sts2Launcher.Core.Logs;

/// <summary>A log file the launcher found. <see cref="Id"/> is "root/relative path" and is the only handle tools accept.</summary>
public sealed record LogEntry(string Id, string Root, string RelativePath, string FullPath, long Size, DateTimeOffset Modified)
{
    public string Name => Path.GetFileName(FullPath);

    public string ModifiedText => Modified.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    public string SizeText => Steam.GameDownloader.FormatSize((ulong)Math.Max(0, Size));
}

/// <summary>
/// Finds log files: anything named like a log (<c>*.log</c>, <c>*.log.1</c>, <c>*.log.old</c>…) or anything inside a
/// <c>logs</c> or <c>sentry/reports</c> folder, below a fixed set of roots. Links are not followed.
/// </summary>
public sealed class LogCatalog(IReadOnlyList<(string Label, string Path)> roots)
{
    private const int MaxDepth = 6;
    private const int MaxEntries = 2000;

    /// <summary>The game's user folder (%APPDATA%\SlayTheSpire2) and the launcher's own logs.</summary>
    public static LogCatalog Default(State.LauncherPaths paths, IEnumerable<string>? gameDirectories = null)
    {
        var roots = new List<(string, string)>
        {
            ("game-data", Launch.GameSettingsFile.DefaultUserDataDir()),
            ("launcher", paths.LogsDir),
        };
        int i = 1;
        foreach (string dir in gameDirectories ?? [])
        {
            roots.Add(($"game{i++}", Path.Combine(dir, "logs")));
        }
        return new LogCatalog(roots);
    }

    public string RootLabel(string root) => root switch
    {
        "game-data" => "游戏数据",
        "launcher" => "启动器",
        _ when root.StartsWith("game", StringComparison.Ordinal) => "游戏目录",
        _ => root,
    };

    /// <summary>All logs, newest first.</summary>
    public IReadOnlyList<LogEntry> Discover(CancellationToken ct = default)
    {
        var result = new List<LogEntry>();
        foreach (var (label, rootPath) in roots)
        {
            if (!Directory.Exists(rootPath)) continue;
            string root = Path.GetFullPath(rootPath);
            Walk(label, root, root, 0, inLogFolder: IsLogFolder(root), result, ct);
            if (result.Count >= MaxEntries) break;
        }
        return result.OrderByDescending(e => e.Modified).ThenBy(e => e.Id, StringComparer.Ordinal).ToList();
    }

    private static void Walk(string label, string root, string dir, int depth, bool inLogFolder, List<LogEntry> result, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        IEnumerable<string> files, folders;
        try
        {
            files = Directory.EnumerateFiles(dir).ToList();
            folders = depth < MaxDepth ? Directory.EnumerateDirectories(dir).ToList() : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }
        foreach (string file in files)
        {
            if (result.Count >= MaxEntries) return;
            var info = new FileInfo(file);
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            if (!inLogFolder && !IsLogFileName(info.Name)) continue;
            string relative = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
            result.Add(new LogEntry(label + "/" + relative, label, relative, file, info.Length, info.LastWriteTimeUtc));
        }
        foreach (string folder in folders)
        {
            if (new DirectoryInfo(folder).Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            Walk(label, root, folder, depth + 1, inLogFolder || IsLogFolder(folder), result, ct);
        }
    }

    internal static bool IsLogFileName(string name)
    {
        string lower = name.ToLowerInvariant();
        if (lower.EndsWith(".log", StringComparison.Ordinal)) return true;
        int index = lower.LastIndexOf(".log.", StringComparison.Ordinal);
        if (index <= 0) return false;
        string suffix = lower[(index + 5)..];
        return suffix is "old" or "bak" || suffix.All(c => char.IsDigit(c) || c == '-' || c == '_');
    }

    private static bool IsLogFolder(string path)
    {
        string normalized = path.Replace('\\', '/').TrimEnd('/').ToLowerInvariant();
        return normalized.EndsWith("/logs", StringComparison.Ordinal) || normalized.EndsWith("/sentry/reports", StringComparison.Ordinal);
    }

    /// <summary>Opens a log for reading while the game may still be writing it.</summary>
    public static StreamReader Open(LogEntry entry) =>
        new(new FileStream(entry.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), detectEncodingFromByteOrderMarks: true);

    /// <summary>The last <paramref name="maxLines"/> lines, for the viewer.</summary>
    public static (List<string> Lines, int FirstLineNumber, bool Truncated) ReadTail(LogEntry entry, int maxLines, string? filter, bool problemsOnly)
    {
        var lines = new Queue<(int, string)>();
        int number = 0;
        bool dropped = false;
        using var reader = Open(entry);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            number++;
            if (problemsOnly && !IsProblem(line)) continue;
            if (!string.IsNullOrEmpty(filter) && !line.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            if (line.Length > 4000) line = line[..4000] + " …";
            lines.Enqueue((number, line));
            if (lines.Count > maxLines)
            {
                lines.Dequeue();
                dropped = true;
            }
        }
        int first = lines.Count > 0 ? lines.Peek().Item1 : 0;
        return (lines.Select(l => $"{l.Item1,6}  {l.Item2}").ToList(), first, dropped);
    }

    public static bool IsProblem(string line) =>
        line.Contains("ERROR", StringComparison.OrdinalIgnoreCase) || line.Contains("Exception", StringComparison.Ordinal)
        || line.Contains("WARN", StringComparison.OrdinalIgnoreCase) || line.Contains("Fatal", StringComparison.OrdinalIgnoreCase)
        || line.Contains("错误", StringComparison.Ordinal) || line.TrimStart().StartsWith("at ", StringComparison.Ordinal);
}
