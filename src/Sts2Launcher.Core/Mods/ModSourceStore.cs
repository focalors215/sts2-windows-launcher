using System.Text.Json;
using System.Text.Json.Serialization;
using Sts2Launcher.Core.IO;

namespace Sts2Launcher.Core.Mods;

[JsonConverter(typeof(JsonStringEnumConverter<ModSourceKind>))]
public enum ModSourceKind
{
    Workshop,
    Nexus,

    /// <summary>Shipped inside the launcher (e.g. the LAN multiplayer MOD).</summary>
    Builtin,
}

/// <summary>
/// Where an installed MOD was downloaded from, so updates can be checked.
/// <see cref="ItemId"/> is the Workshop file ID or Nexus mod ID; <see cref="FileId"/> the Nexus file ID.
/// <see cref="UpdatedAt"/> is the source's own update time (Unix seconds) at install.
/// </summary>
public sealed record ModSource(
    ModSourceKind Kind, string ItemId, string? FileId, string Title, long UpdatedAt, string? Version, DateTimeOffset InstalledAt)
{
    public string Label => Kind switch
    {
        ModSourceKind.Workshop => "创意工坊",
        ModSourceKind.Nexus => "NexusMods",
        _ => "启动器自带",
    };
}

/// <summary>Remembers the download source of each MOD (by MOD id) in one JSON file next to the MOD library.</summary>
public sealed class ModSourceStore(string filePath)
{
    private readonly object _gate = new();
    private Dictionary<string, ModSource>? _cache;

    public ModSource? Get(string modId)
    {
        lock (_gate) return Load().GetValueOrDefault(modId);
    }

    public IReadOnlyDictionary<string, ModSource> All()
    {
        lock (_gate) return new Dictionary<string, ModSource>(Load(), StringComparer.OrdinalIgnoreCase);
    }

    public void Set(IEnumerable<string> modIds, ModSource source)
    {
        lock (_gate)
        {
            var data = Load();
            foreach (string id in modIds) data[id] = source;
            Save(data);
        }
    }

    public void Remove(string modId)
    {
        lock (_gate)
        {
            var data = Load();
            if (data.Remove(modId)) Save(data);
        }
    }

    private Dictionary<string, ModSource> Load()
    {
        if (_cache != null) return _cache;
        try
        {
            if (File.Exists(filePath))
            {
                var data = JsonSerializer.Deserialize<Dictionary<string, ModSource>>(File.ReadAllText(filePath));
                if (data != null) return _cache = new Dictionary<string, ModSource>(data, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (JsonException)
        {
            // Losing source info only disables update checks; the MODs themselves are untouched.
        }
        return _cache = new Dictionary<string, ModSource>(StringComparer.OrdinalIgnoreCase);
    }

    private void Save(Dictionary<string, ModSource> data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        FileUtil.WriteAllTextAtomic(filePath, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
        _cache = data;
    }
}
