using System;
using System.IO;
using System.Text.Json.Nodes;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Runs;

namespace Sts2LauncherBigRoom;

/// <summary>
/// Rooms for more than four players: raises the host's limit, widens the lobby messages (<see cref="WireFormat"/>) and
/// adds the seats the campfire and treasure rooms only have four of (<see cref="RoomLayouts"/>).
/// </summary>
[ModInitializer(nameof(Initialize))]
public static class BigRoomMod
{
    private const string HarmonyId = "sts2launcher.bigroom";
    private const string SettingsFileName = "sts2launcher_lan.json";

    public static void Initialize()
    {
        var harmony = new Harmony(HarmonyId);
        try
        {
            // All or nothing: a bigger room with the old message format would put players in each other's seats.
            WireFormat.Apply(harmony);
            ApplyCapacity(harmony);
        }
        catch (Exception exception)
        {
            harmony.UnpatchAll(HarmonyId);
            Log("This game version is not supported, rooms stay at 4 players: " + exception);
            return;
        }
        RoomLayouts.Apply(harmony);
        Log($"Big rooms enabled, up to {Limit()} players when hosting.");
    }

    private static void ApplyCapacity(Harmony harmony)
    {
        var host = AccessTools.Method(typeof(NetHostGameService), nameof(NetHostGameService.StartENetHost))
            ?? throw new MissingMethodException(nameof(NetHostGameService), nameof(NetHostGameService.StartENetHost));
        var lobby = AccessTools.Constructor(typeof(StartRunLobby),
                new[] { typeof(GameMode), typeof(bool), typeof(INetGameService), typeof(IStartRunLobbyListener), typeof(int) })
            ?? throw new MissingMethodException(nameof(StartRunLobby), ".ctor");
        harmony.Patch(host, prefix: new HarmonyMethod(typeof(BigRoomMod), nameof(HostPrefix)));
        harmony.Patch(lobby, prefix: new HarmonyMethod(typeof(BigRoomMod), nameof(LobbyPrefix)));
    }

    /// <summary>Connections: always the maximum, so a saved run with many players can be continued after lowering the limit.</summary>
    public static void HostPrefix(ref int maxClients) => maxClients = Math.Max(maxClients, RoomSize.Max);

    /// <summary>Seats in a new lobby. The game passes 1 for singleplayer and -1 when joining; leave those alone.</summary>
    public static void LobbyPrefix(INetGameService netService, ref int maxPlayers)
    {
        if (netService.Type == NetGameType.Host && maxPlayers >= RoomSize.Vanilla) maxPlayers = Limit();
    }

    private static int Limit()
    {
        try
        {
            string file = Path.Combine(OS.GetUserDataDir(), SettingsFileName);
            if (File.Exists(file) && JsonNode.Parse(File.ReadAllText(file)) is JsonObject json)
            {
                return RoomSize.Parse(json[RoomSize.SettingsKey]?.ToString());
            }
        }
        catch (Exception exception)
        {
            Log("Could not read the room size setting: " + exception.Message);
        }
        return RoomSize.Default;
    }

    internal static void Log(string message) => GD.Print("[sts2launcher_bigroom] " + message);
}
