using System.IO.Compression;

namespace Sts2Launcher.Core.IO;

/// <summary>
/// Execute permissions and symbolic links, which macOS application bundles need to stay runnable.
/// On Windows these do nothing, and a link in an archive is written as an ordinary file.
/// </summary>
internal static class UnixFiles
{
    private const int TypeMask = 0xF000;
    private const int LinkType = 0xA000;
    private const int MaxLinkLength = 1024;

    private static int Mode(ZipArchiveEntry entry) => (entry.ExternalAttributes >> 16) & 0xFFFF;

    public static bool IsLink(ZipArchiveEntry entry) =>
        !OperatingSystem.IsWindows() && (Mode(entry) & TypeMask) == LinkType && entry.Length is > 0 and <= MaxLinkLength;

    public static bool IsExecutable(ZipArchiveEntry entry) =>
        (Mode(entry) & (int)UnixFileMode.UserExecute) != 0;

    public static string ReadLinkTarget(ZipArchiveEntry entry)
    {
        using var reader = new StreamReader(entry.Open());
        var buffer = new char[MaxLinkLength];
        int length = reader.ReadBlock(buffer, 0, buffer.Length);
        return new string(buffer, 0, length);
    }

    public static void MakeExecutable(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        File.SetUnixFileMode(path, File.GetUnixFileMode(path)
            | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
    }

    /// <summary>
    /// Creates a relative link at <paramref name="linkPath"/>. Returns false, creating nothing, when the link or what it
    /// resolves to would be outside <paramref name="root"/>. A link already pointing there is left alone.
    /// </summary>
    public static bool TryCreateLink(string root, string linkPath, string target)
    {
        if (OperatingSystem.IsWindows()) return true;
        if (target.Length == 0 || target.Contains('\0') || Path.IsPathRooted(target)) return false;
        string parent = Path.GetDirectoryName(Path.GetFullPath(linkPath))!;
        if (!FileUtil.IsWithin(root, linkPath) || !FileUtil.IsWithin(root, Path.GetFullPath(Path.Combine(parent, target)))) return false;

        // The check above is textual. It only holds if no folder on the way to the link, or named by the target,
        // is itself a link that leads somewhere else.
        if (PassesThroughLink(root, parent, "") || PassesThroughLink(root, parent, target)) return false;

        var existing = new FileInfo(linkPath);
        if (existing.LinkTarget == target) return true;
        if (existing.LinkTarget != null || existing.Exists) File.Delete(linkPath);
        else if (Directory.Exists(linkPath)) return false;
        Directory.CreateDirectory(parent);
        File.CreateSymbolicLink(linkPath, target);
        return true;
    }

    /// <summary>
    /// Walks <paramref name="relative"/> from <paramref name="start"/> (or, when empty, from <paramref name="root"/> to
    /// <paramref name="start"/>) and reports whether any step before the last one is a link, or leaves the root.
    /// </summary>
    private static bool PassesThroughLink(string root, string start, string relative)
    {
        string current = Path.GetFullPath(relative.Length == 0 ? root : start);
        string[] parts = (relative.Length == 0 ? Path.GetRelativePath(root, start) : relative)
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i] == ".") continue;
            current = parts[i] == ".." ? Path.GetDirectoryName(current)! : Path.Combine(current, parts[i]);
            if (!FileUtil.IsWithin(root, current)) return true;
            bool last = relative.Length > 0 && i == parts.Length - 1;
            if (!last && new FileInfo(current).LinkTarget != null) return true;
        }
        return false;
    }
}
