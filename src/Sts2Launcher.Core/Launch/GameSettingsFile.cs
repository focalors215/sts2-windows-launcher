using System.Text.Json;
using System.Text.Json.Nodes;
using Sts2Launcher.Core.IO;

namespace Sts2Launcher.Core.Launch;

/// <summary>
/// Edits the MOD section of the game's settings.save (JSON): turns MOD loading on, marks the profile's MODs enabled
/// and puts them first in load order. Every other setting is preserved as-is.
/// </summary>
public static class GameSettingsFile
{
    public const string BackupSuffix = ".sts2launcher.bak";
    private const string ModsDirectorySource = "mods_directory";

    /// <summary>settings.save files under %APPDATA%\SlayTheSpire2 (one per account, possibly one at the root).</summary>
    public static IReadOnlyList<string> Find(string? userDataDir = null)
    {
        userDataDir ??= DefaultUserDataDir();
        if (!Directory.Exists(userDataDir)) return [];
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true };
        return Directory.EnumerateFiles(userDataDir, GameConstants.SettingsFileName, options)
            .Where(p => !p.Contains(Path.DirectorySeparatorChar + "modded" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            // Parked saves of other profiles get their MOD settings when they are switched in.
            .Where(p => !p.Contains(Path.DirectorySeparatorChar + Saves.SaveSlots.StoreDirName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public static string DefaultUserDataDir() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), GameConstants.UserDataDirName);

    /// <summary>Applies the profile's MOD choice. Returns false (and leaves the file alone) when it is not valid JSON.</summary>
    public static bool Apply(string settingsPath, IReadOnlyList<string> enabledModIds)
    {
        JsonObject root;
        try
        {
            root = JsonNode.Parse(File.ReadAllText(settingsPath)) as JsonObject
                ?? throw new JsonException("not an object");
        }
        catch (JsonException)
        {
            return false;
        }

        var modSettings = root["mod_settings"] as JsonObject;
        if (modSettings == null)
        {
            if (enabledModIds.Count == 0) return true;
            modSettings = new JsonObject();
            root["mod_settings"] = modSettings;
        }
        if (enabledModIds.Count > 0)
        {
            modSettings["mods_enabled"] = true;
        }

        var existing = modSettings["mod_list"] as JsonArray ?? [];
        var wanted = new HashSet<string>(enabledModIds, StringComparer.OrdinalIgnoreCase);
        var newList = new JsonArray();
        foreach (string id in enabledModIds)
        {
            var entry = existing.OfType<JsonObject>().FirstOrDefault(e => IsLocalEntry(e, id))?.DeepClone() as JsonObject
                ?? new JsonObject { ["id"] = id, ["source"] = ModsDirectorySource };
            entry["is_enabled"] = true;
            newList.Add(entry);
        }
        foreach (var node in existing)
        {
            if (node is JsonObject obj && wanted.Any(id => IsLocalEntry(obj, id))) continue;
            newList.Add(node?.DeepClone());
        }
        modSettings["mod_list"] = newList;

        string backup = settingsPath + BackupSuffix;
        File.Copy(settingsPath, backup, overwrite: true);
        FileUtil.WriteAllTextAtomic(settingsPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return true;
    }

    private static bool IsLocalEntry(JsonObject entry, string id)
    {
        string? entryId = (entry["id"] ?? entry["name"])?.GetValueKind() == JsonValueKind.String
            ? (string?)(entry["id"] ?? entry["name"])
            : null;
        if (entryId == null || !entryId.Equals(id, StringComparison.OrdinalIgnoreCase)) return false;
        string? source = entry["source"]?.GetValueKind() == JsonValueKind.String ? (string?)entry["source"] : null;
        if (string.IsNullOrWhiteSpace(source)) return true;
        string normalized = source.Trim().ToLowerInvariant().Replace('-', '_');
        return normalized is ModsDirectorySource or "modsdirectory" or "local";
    }
}
