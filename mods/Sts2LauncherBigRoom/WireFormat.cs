using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Lobby;

namespace Sts2LauncherBigRoom;

/// <summary>
/// The game sends a player's lobby seat in 2 bits (seats 0-3; seat 4 would arrive as 0) and the lobby's player list
/// length in 3 bits (7 at most). This widens both to 4 and 5 bits, so every player needs this MOD. The widths match
/// the community "Remove Multiplayer Player Limit" MOD.
/// </summary>
internal static class WireFormat
{
    public static void Apply(Harmony harmony)
    {
        Widen(harmony, typeof(StartRunLobbyPlayer), nameof(StartRunLobbyPlayer.Serialize), nameof(SeatWidth));
        Widen(harmony, typeof(StartRunLobbyPlayer), nameof(StartRunLobbyPlayer.Deserialize), nameof(SeatWidth));
        Widen(harmony, typeof(ClientLobbyJoinResponseMessage), nameof(ClientLobbyJoinResponseMessage.Serialize), nameof(ListWidth));
        Widen(harmony, typeof(ClientLobbyJoinResponseMessage), nameof(ClientLobbyJoinResponseMessage.Deserialize), nameof(ListWidth));
        Widen(harmony, typeof(LobbyBeginRunMessage), nameof(LobbyBeginRunMessage.Serialize), nameof(ListWidth));
        Widen(harmony, typeof(LobbyBeginRunMessage), nameof(LobbyBeginRunMessage.Deserialize), nameof(ListWidth));
    }

    private static void Widen(Harmony harmony, Type type, string method, string transpiler)
    {
        var target = AccessTools.Method(type, method) ?? throw new MissingMethodException(type.Name, method);
        harmony.Patch(target, transpiler: new HarmonyMethod(typeof(WireFormat), transpiler));
    }

    public static IEnumerable<CodeInstruction> SeatWidth(IEnumerable<CodeInstruction> code, MethodBase __originalMethod) =>
        ReplaceBits(code, __originalMethod, 2, 4, "WriteInt", "ReadInt");

    public static IEnumerable<CodeInstruction> ListWidth(IEnumerable<CodeInstruction> code, MethodBase __originalMethod) =>
        ReplaceBits(code, __originalMethod, 3, 5, "WriteList", "ReadList");

    /// <summary>Changes the bit count passed to the one matching call. Anything else means the game has changed.</summary>
    private static IEnumerable<CodeInstruction> ReplaceBits(IEnumerable<CodeInstruction> code, MethodBase original,
        int from, int to, string write, string read)
    {
        var instructions = code.ToList();
        int replaced = 0;
        for (int i = 1; i < instructions.Count; i++)
        {
            if (instructions[i].operand is MethodInfo called && (called.Name == write || called.Name == read)
                && instructions[i - 1].LoadsConstant(from))
            {
                instructions[i - 1].opcode = OpCodes.Ldc_I4;
                instructions[i - 1].operand = to;
                replaced++;
            }
        }
        if (replaced != 1)
        {
            throw new InvalidOperationException(
                $"{original.DeclaringType?.Name}.{original.Name}: expected one {from}-bit value, found {replaced}.");
        }
        return instructions;
    }
}
