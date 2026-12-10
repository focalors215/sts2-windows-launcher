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
        var links = new List<(string Path, ZipArchiveEntry Entry)>();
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
            if (UnixFiles.IsLink(entry))
            {
                links.Add((target, entry));
                continue;
            }
            entry.ExtractToFile(target, overwrite: false);
            if (UnixFiles.IsExecutable(entry)) UnixFiles.MakeExecutable(target);
            done += entry.Length;
            if (total > 0) progress?.Report((double)done / total);
        }
        // Links come last, so no file is ever written through one.
        foreach (var (path, entry) in links)
        {
            if (!UnixFiles.TryCreateLink(root, path, UnixFiles.ReadLinkTarget(entry)))
            {
                throw new InvalidDataException($"压缩包包含不安全的链接：{entry.FullName}");
            }
        }
        progress?.Report(1);
    }

    /// <summary>Archive types MODs come in. Zip uses the built-in reader; 7z and rar go through SharpCompress.</summary>
    public static readonly string[] ArchiveExtensions = [".zip", ".7z", ".rar"];

    public static bool IsArchive(string path) =>
        ArchiveExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Extracts a .zip, .7z or .rar with the same safety checks as <see cref="Extract"/>.</summary>
    public static void ExtractAny(string archivePath, string destination, Limits limits, CancellationToken cancellationToken = default)
    {
        if (Path.GetExtension(archivePath).Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            Extract(archivePath, destination, limits, cancellationToken: cancellationToken);
            return;
        }

        SharpCompress.Archives.IArchive archive;
        try
        {
            archive = SharpCompress.Archives.ArchiveFactory.OpenArchive(archivePath, new SharpCompress.Readers.ReaderOptions());
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new InvalidDataException("无法识别这个压缩包：" + exception.Message);
        }
        using (archive)
        {
            var entries = archive.Entries.ToList();
            if (entries.Count > limits.MaxEntries)
            {
                throw new InvalidDataException($"压缩包条目过多（{entries.Count}），上限 {limits.MaxEntries}。");
            }
            if (entries.Sum(e => Math.Max(0, e.Size)) > limits.MaxTotalBytes)
            {
                throw new InvalidDataException("压缩包解压后过大，已拒绝。");
            }
            if (entries.Any(e => e.IsEncrypted))
            {
                throw new InvalidDataException("不支持加密的压缩包。");
            }

            Directory.CreateDirectory(destination);
            string root = Path.GetFullPath(destination);
            long written = 0;
            using var reader = archive.ExtractAllEntries();
            while (reader.MoveToNextEntry())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = reader.Entry;
                string name = (entry.Key ?? "").Replace('\\', '/');
                if (name.Length == 0) continue;
                if (Path.IsPathRooted(name) || name.Contains(':') || entry.LinkTarget != null)
                {
                    throw new InvalidDataException($"压缩包包含不安全的路径：{entry.Key}");
                }
                string target = Path.GetFullPath(Path.Combine(root, name));
                if (!FileUtil.IsWithin(root, target))
                {
                    throw new InvalidDataException($"压缩包包含越界路径：{entry.Key}");
                }
                if (entry.IsDirectory)
                {
                    Directory.CreateDirectory(target);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var input = reader.OpenEntryStream();
                using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
                var buffer = new byte[81920];
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    written += read;
                    // Sizes in headers can lie; enforce the limit on what is actually written.
                    if (written > limits.MaxTotalBytes) throw new InvalidDataException("压缩包解压后过大，已拒绝。");
                    output.Write(buffer, 0, read);
                }
            }
        }
    }
}
