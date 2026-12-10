using System.IO.Compression;

namespace Sts2Launcher.Core.IO;

/// <summary>Extracts zip files while refusing paths that escape the target and archives that are absurdly large.</summary>
public static class SafeZip
{
    public sealed record Limits(long MaxTotalBytes, int MaxEntries)
    {
        public static readonly Limits Game = new(16L * 1024 * 1024 * 1024, 200_000);
        public static readonly Limits Mod = new(2L * 1024 * 1024 * 1024, 50_000);
    }

    public static void Extract(string zipPath, string destination, Limits limits, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        if (archive.Entries.Count > limits.MaxEntries)
        {
            throw new InvalidDataException($"压缩包条目过多（{archive.Entries.Count}），上限 {limits.MaxEntries}。");
        }
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            total += entry.Length;
            if (total > limits.MaxTotalBytes)
            {
                throw new InvalidDataException("压缩包解压后过大，已拒绝。");
            }
        }

        Directory.CreateDirectory(destination);
        string root = Path.GetFullPath(destination);
        long done = 0;
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = entry.FullName.Replace('\\', '/');
            if (name.Length == 0) continue;
            if (Path.IsPathRooted(name) || name.Contains(':'))
            {
                throw new InvalidDataException($"压缩包包含不安全的路径：{entry.FullName}");
            }
            string target = Path.GetFullPath(Path.Combine(root, name));
            if (!FileUtil.IsWithin(root, target))
            {
                throw new InvalidDataException($"压缩包包含越界路径：{entry.FullName}");
            }
            if (name.EndsWith('/'))
            {
                Directory.CreateDirectory(target);
                continue;
            }
            if (entry.IsEncrypted)
            {
                throw new InvalidDataException($"不支持加密的压缩包条目：{entry.FullName}");
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: false);
            done += entry.Length;
            if (total > 0) progress?.Report((double)done / total);
        }
        progress?.Report(1);
    }
}
