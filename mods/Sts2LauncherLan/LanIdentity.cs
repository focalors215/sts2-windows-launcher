using System;
using System.Buffers.Binary;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Sts2LauncherLan;

/// <summary>Player IDs and names for LAN play. Shared with the launcher (compiled into its tests too).</summary>
public static class LanIdentity
{
    public const string SettingsFileName = "sts2launcher_lan.json";

    /// <summary>IDs up to here are the game's own (1 = host, 1000/2000/3000 = its test clients); random IDs stay above.</summary>
    public const ulong ReservedMax = 10000;

    public static string NormalizeName(string name) =>
        new string((name ?? "").Trim().Where(c => !char.IsControl(c)).Take(32).ToArray());

    /// <summary>
    /// The peer ID a player name stands for, or null for no name. A number above 1 is used as is; any other text is
    /// hashed exactly like the Android launcher's custom player ID, so both platforms agree.
    /// </summary>
    public static ulong? PeerIdFor(string name)
    {
        name = NormalizeName(name);
        if (name.Length == 0) return null;
        if (ulong.TryParse(name, out ulong number) && number > 1) return number;
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(name));
        ulong value = BinaryPrimitives.ReadUInt64BigEndian(hash.AsSpan(0, 8)) & 0x7FFFFFFFFFFFFFFFUL;
        return value <= 1 ? value + 2 : value;
    }

    public static ulong NewRandomPeerId()
    {
        ulong id = 0;
        while (id <= ReservedMax) id = BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8)) & 0x7FFFFFFFFFFFFFFFUL;
        return id;
    }

    /// <summary>How other players are shown (the game would show raw numbers): the host, or "Player 1234" from the ID.</summary>
    public static string DefaultName(ulong playerId, bool chinese) => playerId switch
    {
        1UL => chinese ? "房主" : "Host",
        _ => (chinese ? "玩家 " : "Player ") + (playerId % 10000UL).ToString("0000"),
    };
}
