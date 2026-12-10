using Sts2Launcher.Core.IO;

namespace Sts2Launcher.Core.Mods;

/// <summary>A MOD found on disk: its manifest and the files that belong to it.</summary>
public sealed record FoundMod(ModManifest Manifest, string ManifestPath, string Directory, IReadOnlyList<string> Files, IReadOnlyList<string> SubDirectories);

/// <summary>Finds MOD manifests in a folder tree, the way the game's MOD loader scans its mods folder.</summary>
public static class ModScanner
{
    public static IReadOnlyList<FoundMod> Scan(string root, int maxDepth = 8)
    {
        var found = new List<FoundMod>();
        if (Directory.Exists(root)) ScanDirectory(root, maxDepth, found);
        return found;
    }

    private static void ScanDirectory(string dir, int depth, List<FoundMod> found)
    {
        var manifests = ManifestsIn(dir);
        if (manifests.Count == 1)
        {
            // One MOD per folder: it owns every file and every subfolder that is not itself another MOD.
            var (path, manifest) = manifests[0];
            var subDirs = new List<string>();
            foreach (string sub in Directory.EnumerateDirectories(dir))
            {
                if (FileUtil.IsReparsePoint(sub)) continue;
                if (depth > 0 && Scan(sub, depth - 1).Count > 0) ScanDirectory(sub, depth - 1, found);
                else subDirs.Add(sub);
            }
            found.Add(new FoundMod(manifest, path, dir, Directory.GetFiles(dir), subDirs));
            return;
        }
        if (manifests.Count > 1)
        {
            // Several MODs share a folder: give each only the files named after it.
            var files = Directory.GetFiles(dir);
            foreach (var (path, manifest) in manifests)
            {
                var stems = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    manifest.Id,
                    Path.GetFileNameWithoutExtension(path),
                };
                if (manifest.PckName is { Length: > 0 } pck) stems.Add(Path.GetFileNameWithoutExtension(pck));
                var own = files.Where(f => stems.Contains(Path.GetFileNameWithoutExtension(f)) || f == path).ToList();
                found.Add(new FoundMod(manifest, path, dir, own, []));
            }
        }
        if (depth == 0) return;
        foreach (string sub in Directory.EnumerateDirectories(dir))
        {
            if (!FileUtil.IsReparsePoint(sub)) ScanDirectory(sub, depth - 1, found);
        }
    }

    private static List<(string Path, ModManifest Manifest)> ManifestsIn(string dir)
    {
        var result = new List<(string, ModManifest)>();
        foreach (string file in Directory.EnumerateFiles(dir, "*.json"))
        {
            string name = Path.GetFileName(file);
            if (name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var info = new FileInfo(file);
            if (info.Length > 1024 * 1024) continue;
            var manifest = ModManifest.TryParse(File.ReadAllText(file));
            if (manifest == null) continue;
            if (!LooksLikeModManifest(dir, file, manifest)) continue;
            result.Add((file, manifest));
        }
        return result;
    }

    private static bool LooksLikeModManifest(string dir, string file, ModManifest manifest)
    {
        if (Path.GetFileName(file).Equals(ModManifest.GenericManifestName, StringComparison.OrdinalIgnoreCase)) return true;
        if (manifest.HasDll != null || manifest.HasPck != null) return true;
        string stem = Path.GetFileNameWithoutExtension(file);
        return File.Exists(Path.Combine(dir, stem + ".dll")) || File.Exists(Path.Combine(dir, stem + ".pck"));
    }
}
