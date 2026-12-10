using System.Security.Cryptography;
using Sts2Launcher.Core.IO;

namespace Sts2Launcher.Core.Steam;

/// <summary>A file as listed in a depot manifest. <see cref="Path"/> uses the manifest's separators.</summary>
public sealed record DepotFile(string Path, ulong Size, byte[] Sha1, bool IsDirectory);

public sealed class DepotPathException(string message) : Exception(message);

/// <summary>Decides which manifest files are missing or different on disk, so an interrupted download resumes.</summary>
public static class DepotPlan
{
    /// <summary>Maps a manifest path into <paramref name="root"/>, refusing anything that would land outside it.</summary>
    public static string LocalPath(string root, string manifestPath)
    {
        string relative = manifestPath.Replace('\\', '/').Trim('/');
        if (relative.Length == 0) throw new DepotPathException("清单里有空路径。");
        foreach (string part in relative.Split('/'))
        {
            if (part is "" or "." or ".." || part.Contains(':')) throw new DepotPathException($"清单里有不安全的路径：{manifestPath}");
        }
        string full = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, relative.Replace('/', System.IO.Path.DirectorySeparatorChar)));
        if (!FileUtil.IsWithin(root, full)) throw new DepotPathException($"清单里的路径跑到了目标文件夹外面：{manifestPath}");
        return full;
    }

    /// <summary>Files that must be downloaded: missing, wrong size, or wrong SHA-1.</summary>
    public static List<DepotFile> FilesToFetch(string root, IEnumerable<DepotFile> files, CancellationToken ct = default)
    {
        var result = new List<DepotFile>();
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            if (file.IsDirectory) continue;
            string path = LocalPath(root, file.Path);
            if (!IsComplete(path, file)) result.Add(file);
        }
        return result;
    }

    public static bool IsComplete(string path, DepotFile file)
    {
        var info = new FileInfo(path);
        if (!info.Exists || (ulong)info.Length != file.Size) return false;
        if (file.Sha1.Length == 0) return true;
        return Sha1(path).AsSpan().SequenceEqual(file.Sha1);
    }

    public static byte[] Sha1(string path)
    {
        using var stream = File.OpenRead(path);
        return SHA1.HashData(stream);
    }
}
