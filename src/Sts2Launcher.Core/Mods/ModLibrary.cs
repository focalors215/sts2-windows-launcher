using Sts2Launcher.Core.IO;
using Sts2Launcher.Core.State;

namespace Sts2Launcher.Core.Mods;

public sealed record InstalledMod(ModManifest Manifest, string Directory)
{
    public string Id => Manifest.Id;
}

public sealed record ModImportResult(IReadOnlyList<ModManifest> Imported, IReadOnlyList<ModManifest> SkippedExisting);

public sealed class ModImportException(string message) : Exception(message);

/// <summary>
/// The launcher's own MOD collection, one folder per MOD id. Profiles choose from it; nothing here is loaded by the
/// game until a launch copies the chosen MODs into the game's mods folder.
/// </summary>
public sealed class ModLibrary
{
    private readonly LauncherPaths _paths;

    public ModLibrary(LauncherPaths paths)
    {
        _paths = paths;
    }

    public string Root => _paths.ModsDir;

    public IReadOnlyList<InstalledMod> List()
    {
        var result = new List<InstalledMod>();
        if (!Directory.Exists(Root)) return result;
        foreach (string dir in Directory.EnumerateDirectories(Root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var found = ModScanner.Scan(dir);
            var match = found.FirstOrDefault(m => m.Manifest.Id.Equals(Path.GetFileName(dir), StringComparison.OrdinalIgnoreCase))
                ?? found.FirstOrDefault();
            if (match != null) result.Add(new InstalledMod(match.Manifest, dir));
        }
        return result;
    }

    public InstalledMod? Find(string id) =>
        List().FirstOrDefault(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Imports MODs from a .zip, a folder, or one file of a MOD (its .json, .dll or .pck).</summary>
    public ModImportResult Import(string source, bool replaceExisting, CancellationToken cancellationToken = default)
    {
        if ((Directory.Exists(source) || File.Exists(source)) && FileUtil.IsWithin(Root, source))
        {
            throw new ModImportException("这已经是 MOD 库里的文件，不需要再导入。");
        }
        string staging = _paths.NewStagingDirectory();
        try
        {
            IReadOnlyList<FoundMod> found;
            if (Directory.Exists(source))
            {
                found = ModScanner.Scan(source);
            }
            else if (File.Exists(source) && source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                string extracted = Path.Combine(staging, "extracted");
                try
                {
                    SafeZip.Extract(source, extracted, SafeZip.Limits.Mod, cancellationToken: cancellationToken);
                }
                catch (InvalidDataException exception)
                {
                    throw new ModImportException(exception.Message);
                }
                found = ModScanner.Scan(extracted);
            }
            else if (File.Exists(source))
            {
                string full = Path.GetFullPath(source);
                found = ModScanner.Scan(Path.GetDirectoryName(full)!, maxDepth: 0)
                    .Where(m => m.Files.Any(f => Path.GetFullPath(f) == full))
                    .ToList();
            }
            else
            {
                throw new ModImportException("找不到要导入的文件或文件夹。");
            }

            if (found.Count == 0)
            {
                throw new ModImportException("没有找到 MOD 清单（与 MOD 同名的 .json 或 mod_manifest.json）。");
            }
            var duplicate = found.GroupBy(m => m.Manifest.Id, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
            if (duplicate != null)
            {
                throw new ModImportException($"同一次导入里有多个 id 为 {duplicate.Key} 的 MOD，请分开导入。");
            }
            foreach (var mod in found)
            {
                if (!FileUtil.IsSafeName(mod.Manifest.Id))
                {
                    throw new ModImportException($"MOD id “{mod.Manifest.Id}”不能用作文件夹名，已拒绝。");
                }
            }

            var imported = new List<ModManifest>();
            var skipped = new List<ModManifest>();
            Directory.CreateDirectory(Root);
            foreach (var mod in found)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string target = Path.Combine(Root, mod.Manifest.Id);
                if (Directory.Exists(target) && !replaceExisting)
                {
                    skipped.Add(mod.Manifest);
                    continue;
                }
                string prepared = Path.Combine(staging, "out", mod.Manifest.Id);
                Directory.CreateDirectory(prepared);
                foreach (string file in mod.Files)
                {
                    File.Copy(file, Path.Combine(prepared, Path.GetFileName(file)), overwrite: true);
                }
                foreach (string sub in mod.SubDirectories)
                {
                    FileUtil.CopyDirectory(sub, Path.Combine(prepared, Path.GetFileName(sub)));
                }
                ReplaceDirectory(prepared, target, staging);
                imported.Add(mod.Manifest);
            }
            return new ModImportResult(imported, skipped);
        }
        finally
        {
            FileUtil.DeleteDirectory(staging);
        }
    }

    public void Remove(string id)
    {
        if (!FileUtil.IsSafeName(id)) throw new ArgumentException("无效的 MOD id。", nameof(id));
        string target = Path.Combine(Root, id);
        if (Directory.Exists(target)) FileUtil.DeleteDirectory(target);
    }

    private static void ReplaceDirectory(string prepared, string target, string staging)
    {
        if (!Directory.Exists(target))
        {
            Directory.Move(prepared, target);
            return;
        }
        // Move the old copy aside first so a failure never leaves the MOD half-replaced.
        string old = Path.Combine(staging, "old-" + Guid.NewGuid().ToString("N"));
        Directory.Move(target, old);
        try
        {
            Directory.Move(prepared, target);
        }
        catch
        {
            Directory.Move(old, target);
            throw;
        }
    }
}
