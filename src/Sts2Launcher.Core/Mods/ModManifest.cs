using System.Text.Json;

namespace Sts2Launcher.Core.Mods;

public sealed record ModDependency(string Id, string? MinVersion);

/// <summary>Metadata from a MOD's manifest JSON. Field spellings vary between MODs, so several aliases are accepted.</summary>
public sealed record ModManifest(
    string Id,
    string Name,
    string? Version,
    string? Author,
    string? Description,
    string? MinGameVersion,
    bool? HasDll,
    bool? HasPck,
    string? PckName,
    IReadOnlyList<ModDependency> Dependencies)
{
    public const string GenericManifestName = "mod_manifest.json";

    /// <summary>Returns null when the JSON is not a MOD manifest.</summary>
    public static ModManifest? TryParse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            string? id = First(root, "id", "mod_id", "modId", "ID")?.Trim();
            if (string.IsNullOrEmpty(id)) return null;
            return new ModManifest(
                id,
                First(root, "name", "display_name", "Name")?.Trim() is { Length: > 0 } name ? name : id,
                First(root, "version", "mod_version", "Version"),
                ReadAuthor(root),
                First(root, "description", "desc", "Description"),
                First(root, "min_game_version", "minGameVersion", "game_version"),
                Bool(root, "has_dll", "hasDll"),
                Bool(root, "has_pck", "hasPck"),
                First(root, "pck_name", "pckName", "PckName"),
                ReadDependencies(root));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? First(JsonElement root, params string[] names)
    {
        foreach (string name in names)
        {
            if (root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(value.GetString()))
            {
                return value.GetString();
            }
        }
        return null;
    }

    private static bool? Bool(JsonElement root, params string[] names)
    {
        foreach (string name in names)
        {
            if (root.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                return value.GetBoolean();
            }
        }
        return null;
    }

    private static string? ReadAuthor(JsonElement root)
    {
        string? direct = First(root, "author", "authors", "Author");
        if (direct != null) return direct;
        foreach (string key in new[] { "author_list", "contributors", "authors" })
        {
            if (!root.TryGetProperty(key, out var array) || array.ValueKind != JsonValueKind.Array) continue;
            var names = new List<string>();
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String) names.Add(item.GetString()!);
                else if (item.ValueKind == JsonValueKind.Object && First(item, "name", "id") is { } n) names.Add(n);
            }
            if (names.Count > 0) return string.Join(", ", names);
        }
        return null;
    }

    private static List<ModDependency> ReadDependencies(JsonElement root)
    {
        var result = new List<ModDependency>();
        if (!root.TryGetProperty("dependencies", out var array) || array.ValueKind != JsonValueKind.Array) return result;
        foreach (var item in array.EnumerateArray())
        {
            string? id = null, min = null;
            if (item.ValueKind == JsonValueKind.String) id = item.GetString();
            else if (item.ValueKind == JsonValueKind.Object)
            {
                id = First(item, "id", "name", "mod_id");
                min = First(item, "min_version", "version");
            }
            id = id?.Trim();
            if (!string.IsNullOrEmpty(id) && result.All(d => !d.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
            {
                result.Add(new ModDependency(id, min));
            }
        }
        return result;
    }
}
