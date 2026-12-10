using System.Security.Cryptography;
using System.Text;

namespace Sts2Launcher.Core.IO;

public static class FileUtil
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    /// <summary>Writes text through a temporary file so a crash never leaves a half-written file.</summary>
    public static void WriteAllTextAtomic(string path, string content)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, content, Utf8NoBom);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    public static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    public static void CopyDirectory(string source, string destination, Func<string, bool>? includeDirectory = null)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        }
        foreach (string dir in Directory.EnumerateDirectories(source))
        {
            if (IsReparsePoint(dir)) continue;
            if (includeDirectory != null && !includeDirectory(dir)) continue;
            CopyDirectory(dir, Path.Combine(destination, Path.GetFileName(dir)), includeDirectory);
        }
    }

    /// <summary>Deletes a directory tree without following junctions or symlinks out of it.</summary>
    public static void DeleteDirectory(string path)
    {
        if (!Directory.Exists(path)) return;
        var info = new DirectoryInfo(path);
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            info.Delete();
            return;
        }
        // List everything and remove the links first: once its target is gone, a link to a folder no longer counts
        // as a folder, and would be left behind.
        var entries = info.GetFileSystemInfos();
        var links = entries.Where(e => e.LinkTarget != null).ToList();
        foreach (var link in links)
        {
            link.Delete();
        }
        foreach (var entry in entries.Except(links))
        {
            if (entry is DirectoryInfo dir)
            {
                DeleteDirectory(dir.FullName);
            }
            else
            {
                entry.Attributes = FileAttributes.Normal;
                entry.Delete();
            }
        }
        info.Delete();
    }

    public static bool IsReparsePoint(string path) =>
        File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    /// <summary>True when <paramref name="candidate"/> is <paramref name="root"/> or lies inside it.</summary>
    public static bool IsWithin(string root, string candidate)
    {
        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string fullCandidate = Path.GetFullPath(candidate);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return fullCandidate.Equals(fullRoot, comparison)
            || fullCandidate.StartsWith(fullRoot + Path.DirectorySeparatorChar, comparison);
    }

    /// <summary>A name that is safe to use as a single directory name on Windows.</summary>
    public static bool IsSafeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 120) return false;
        if (name is "." or "..") return false;
        if (name.EndsWith('.') || name.EndsWith(' ') || name.StartsWith(' ')) return false;
        foreach (char c in name)
        {
            if (c < 32 || "<>:\"/\\|?*".Contains(c)) return false;
        }
        string stem = name.Split('.')[0].ToUpperInvariant();
        string[] reserved = ["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"];
        return !reserved.Contains(stem);
    }
}
