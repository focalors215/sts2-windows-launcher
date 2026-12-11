using System.Text.Json;
using System.Text.Json.Nodes;
using Sts2Launcher.Core.IO;
using Sts2LauncherBigRoom;
using Sts2LauncherLan;

namespace Sts2Launcher.Core.Lan;

/// <summary>
/// The multiplayer MODs' settings file in the game's user folder (%APPDATA%\SlayTheSpire2\sts2launcher_lan.json). The
/// launcher edits only the player name, the compatibility MOD names and the room size; fields the LAN MOD keeps (peer ID,
/// last address) are preserved.
/// </summary>
public sealed class LanSettingsFile(string userDataDir)
{
    public string FilePath { get; } = Path.Combine(userDataDir, LanIdentity.SettingsFileName);

    public string PlayerName { get; set; } = "";
    public List<string> CompatibilityModNames { get; set; } = [];
    /// <summary>Seats when hosting with the big-room MOD enabled.</summary>
    public int MaxPlayers { get; set; } = RoomSize.Default;
    public ulong? RandomPeerId { get; private set; }

    /// <summary>The peer ID this computer joins with (null until the MOD has run once and no name is set).</summary>
    public ulong? PeerId => LanIdentity.PeerIdFor(PlayerName) ?? RandomPeerId;

    public static LanSettingsFile Load(string userDataDir)
    {
        var file = new LanSettingsFile(userDataDir);
        var json = file.Read();
        file.PlayerName = LanIdentity.NormalizeName(json["player_name"]?.ToString() ?? "");
        file.CompatibilityModNames = (json["compatibility_mod_names"] as JsonArray ?? [])
            .Select(n => n?.ToString().Trim() ?? "").Where(n => n.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        file.MaxPlayers = RoomSize.Parse(json[RoomSize.SettingsKey]?.ToString());
        if (ulong.TryParse(json["peer_id"]?.ToString(), out ulong id) && id > LanIdentity.ReservedMax) file.RandomPeerId = id;
        return file;
    }

    public void Save()
    {
        var json = Read();
        json["player_name"] = LanIdentity.NormalizeName(PlayerName);
        var names = new JsonArray();
        foreach (string name in CompatibilityModNames.Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.Ordinal))
        {
            names.Add(name);
        }
        json["compatibility_mod_names"] = names;
        json[RoomSize.SettingsKey] = RoomSize.Clamp(MaxPlayers);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        FileUtil.WriteAllTextAtomic(FilePath, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private JsonObject Read()
    {
        try
        {
            if (File.Exists(FilePath) && JsonNode.Parse(File.ReadAllText(FilePath)) is JsonObject json) return json;
        }
        catch (JsonException)
        {
            // A broken file is replaced by a fresh one; the MOD then picks a new random peer ID.
        }
        return new JsonObject();
    }
}
