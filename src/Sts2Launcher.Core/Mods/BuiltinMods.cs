using System.Reflection;
using System.Text.Json;
using Sts2Launcher.Core.IO;

namespace Sts2Launcher.Core.Mods;

/// <summary>
/// MODs that ship inside the launcher (embedded as <c>builtin/&lt;folder&gt;/&lt;file&gt;</c>). On startup each one is
/// put into the MOD library, or updated when the shipped version differs. Enabling them is still the user's choice,
/// per profile. A built-in MOD the user deleted is not brought back (until its version changes).
/// </summary>
public static class BuiltinMods
{
    private const string Prefix = "builtin/";

    /// <summary>Resource names, with '/' separators whatever OS built them.</summary>
    private static IEnumerable<(string Normalized, string Actual)> Resources() =>
        typeof(BuiltinMods).Assembly.GetManifestResourceNames().Select(n => (n.Replace('\\', '/'), n));

    public static IReadOnlyList<string> Folders() =>
        Resources().Select(r => r.Normalized)
            .Where(n => n.StartsWith(Prefix, StringComparison.Ordinal) && n.Count(c => c == '/') == 2)
            .Select(n => n.Split('/')[1])
            .Distinct(StringComparer.Ordinal)
            .ToList();

    public static IReadOnlyList<string> EnsureInstalled(LauncherService service)
    {
        var changed = new List<string>();
        string stateFile = Path.Combine(service.Paths.DataRoot, "builtin-mods.json");
        var state = LoadState(stateFile);
        foreach (string folder in Folders())
        {
            try
            {
                string staging = service.Paths.NewStagingDirectory();
                try
                {
                    string dir = Path.Combine(staging, folder);
                    Extract(folder, dir);
                    var found = ModScanner.Scan(dir).FirstOrDefault();
                    if (found == null) continue;
                    var manifest = found.Manifest;
                    string version = manifest.Version ?? "";
                    var installed = service.Mods.Find(manifest.Id);
                    state.TryGetValue(manifest.Id, out string? recorded);

                    bool removedByUser = installed == null && recorded == version;
                    bool upToDate = installed != null && installed.Manifest.Version == version;
                    if (removedByUser || upToDate) continue;

                    service.Mods.Import(dir, replaceExisting: true);
                    service.ModSources.Set([manifest.Id],
                        new ModSource(ModSourceKind.Builtin, manifest.Id, null, manifest.Name, 0, version, DateTimeOffset.Now));
                    state[manifest.Id] = version;
                    changed.Add($"{manifest.Name} {version}");
                }
                finally
                {
                    if (Directory.Exists(staging)) FileUtil.DeleteDirectory(staging);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ModImportException or InvalidDataException)
            {
                // A failure here must not stop the launcher; the MOD just is not offered this time.
            }
        }
        if (changed.Count > 0)
        {
            Directory.CreateDirectory(service.Paths.DataRoot);
            FileUtil.WriteAllTextAtomic(stateFile, JsonSerializer.Serialize(state));
        }
        return changed;
    }

    private static void Extract(string folder, string destination)
    {
        var assembly = typeof(BuiltinMods).Assembly;
        Directory.CreateDirectory(destination);
        foreach (var (name, actual) in Resources().Where(r => r.Normalized.StartsWith(Prefix + folder + "/", StringComparison.Ordinal)))
        {
            string file = name[(Prefix.Length + folder.Length + 1)..];
            if (!FileUtil.IsSafeName(file)) continue;
            using var input = assembly.GetManifestResourceStream(actual)!;
            using var output = File.Create(Path.Combine(destination, file));
            input.CopyTo(output);
        }
    }

    private static Dictionary<string, string> LoadState(string file)
    {
        try
        {
            if (File.Exists(file))
            {
                var data = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file));
                if (data != null) return new Dictionary<string, string>(data, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (JsonException)
        {
        }
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }
}
