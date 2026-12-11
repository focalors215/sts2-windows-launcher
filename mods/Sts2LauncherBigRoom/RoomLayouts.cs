using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.TreasureRoomRelic;
using MegaCrit.Sts2.Core.Runs;

namespace Sts2LauncherBigRoom;

/// <summary>
/// The screens that are built for four players: the campfire has four seats (a fifth player crashes it) and the treasure
/// room has ready-made layouts for six relics at most (more and nobody can pick). Combat and the shop already arrange
/// any number. Adapted from the Android launcher's compatibility pack (ExtendedMultiplayerRoomPatches, MIT).
/// </summary>
internal static class RoomLayouts
{
    private const string TreasureHolderScene = "ui/treasure_relic_holder";

    private static readonly FieldInfo HolderLayouts = AccessTools.Field(typeof(NTreasureRoomRelicCollection), "_holderLayouts");
    private static readonly FieldInfo HoldersInUse = AccessTools.Field(typeof(NTreasureRoomRelicCollection), "_holdersInUse");
    private static readonly FieldInfo TreasureRunState = AccessTools.Field(typeof(NTreasureRoomRelicCollection), "_runState");
    private static readonly FieldInfo RelicContainer = AccessTools.Field(typeof(NTreasureRoomRelicCollection), "_relicContainer");
    private static readonly FieldInfo Seats = AccessTools.Field(typeof(NRestSiteRoom), "_characterContainers");
    private static readonly FieldInfo RestSiteRunState = AccessTools.Field(typeof(NRestSiteRoom), "_runState");

    public static void Apply(Harmony harmony)
    {
        Try("campfire", () =>
        {
            Require(Seats, RestSiteRunState);
            harmony.Patch(AccessTools.Method(typeof(NRestSiteRoom), nameof(NRestSiteRoom._Ready)),
                prefix: new HarmonyMethod(typeof(RoomLayouts), nameof(CampfirePrefix)),
                postfix: new HarmonyMethod(typeof(RoomLayouts), nameof(CampfirePostfix)));
        });
        Try("treasure relics", () =>
        {
            Require(HolderLayouts, RelicContainer);
            harmony.Patch(AccessTools.Method(typeof(NTreasureRoomRelicCollection), nameof(NTreasureRoomRelicCollection.InitializeRelics)),
                prefix: new HarmonyMethod(typeof(RoomLayouts), nameof(TreasurePrefix)));
        });
        Try("treasure focus", () =>
        {
            Require(HoldersInUse, TreasureRunState);
            harmony.Patch(AccessTools.PropertyGetter(typeof(NTreasureRoomRelicCollection), nameof(NTreasureRoomRelicCollection.DefaultFocusedControl)),
                prefix: new HarmonyMethod(typeof(RoomLayouts), nameof(FocusPrefix)));
        });
        Try("treasure hands", () =>
            harmony.Patch(AccessTools.Method(typeof(NHandImage), nameof(NHandImage._Ready)),
                postfix: new HarmonyMethod(typeof(RoomLayouts), nameof(HandPostfix))));
    }

    private static void Try(string what, Action patch)
    {
        try
        {
            patch();
        }
        catch (Exception exception)
        {
            BigRoomMod.Log($"Could not patch the {what} for more players: {exception}");
        }
    }

    private static void Require(params FieldInfo[] fields)
    {
        if (fields.Any(f => f == null)) throw new MissingFieldException("A field was renamed in this game version.");
    }

    // ----- Campfire -----

    /// <summary>
    /// Fills the seat list before the game adds its own four, so the first N entries (the ones it uses) are ours.
    /// </summary>
    public static void CampfirePrefix(NRestSiteRoom __instance)
    {
        try
        {
            int players = (RestSiteRunState.GetValue(__instance) as IRunState)?.Players.Count ?? 0;
            var seats = (List<Control>)Seats.GetValue(__instance);
            if (players <= RoomSize.Vanilla || seats.Count > 0) return;

            var background = __instance.GetNode<Control>("BgContainer");
            for (int i = 0; i < players; i++)
            {
                if (i < RoomSize.Vanilla)
                {
                    seats.Add(background.GetNode<Control>("Character_" + (i + 1)));
                    continue;
                }
                var seat = new Control { Name = "ExtraCharacter_" + (i + 1), MouseFilter = Control.MouseFilterEnum.Ignore };
                background.AddChild(seat);
                seats.Add(seat);
            }
            ArrangeSeats(seats);
        }
        catch (Exception exception)
        {
            BigRoomMod.Log("Could not add campfire seats: " + exception);
        }
    }

    public static void CampfirePostfix(NRestSiteRoom __instance)
    {
        int players = (RestSiteRunState.GetValue(__instance) as IRunState)?.Players.Count ?? 0;
        var seats = (List<Control>)Seats.GetValue(__instance);
        if (players > RoomSize.Vanilla && seats.Count > players) seats.RemoveRange(players, seats.Count - players);
    }

    /// <summary>Up to eight in a shallow arc around the fire, more in rows.</summary>
    private static void ArrangeSeats(IReadOnlyList<Control> seats)
    {
        if (seats.Count <= 8)
        {
            float span = Mathf.Min(1000f, 615f + (seats.Count - RoomSize.Vanilla) * 100f);
            float scale = 0.5f * Mathf.Min(1f, 6f / seats.Count);
            for (int i = 0; i < seats.Count; i++)
            {
                float across = (float)i / (seats.Count - 1);
                Place(seats[i], new Vector2(932f + (across - 0.5f) * span, 583f + 66f * Mathf.Abs(across * 2f - 1f)), scale);
            }
            return;
        }

        int columns = Math.Min(10, (int)Math.Ceiling(Math.Sqrt(seats.Count * 2f)));
        int rows = (seats.Count + columns - 1) / columns;
        float cellWidth = 1200f / columns;
        float cellHeight = 260f / rows;
        float rowScale = Mathf.Max(0.2f, Mathf.Min(0.4f, 1.5f / rows));
        for (int i = 0; i < seats.Count; i++)
        {
            int row = i / columns;
            int inRow = Math.Min(columns, seats.Count - row * columns);
            Place(seats[i], new Vector2(932f - inRow * cellWidth * 0.5f + (i % columns + 0.5f) * cellWidth,
                510f + (row + 0.5f) * cellHeight), rowScale);
        }
    }

    private static void Place(Control control, Vector2 position, float scale)
    {
        ResetAnchors(control);
        control.Position = position;
        control.Scale = Vector2.One * scale;
    }

    // ----- Treasure room -----

    /// <summary>The game picks the layout at index (relic count - 1); build the missing ones.</summary>
    public static void TreasurePrefix(NTreasureRoomRelicCollection __instance)
    {
        try
        {
            int relics = RunManager.Instance.TreasureRoomRelicSynchronizer.CurrentRelics?.Count ?? 0;
            var layouts = (List<Control>)HolderLayouts.GetValue(__instance);
            var container = (Control)RelicContainer.GetValue(__instance);
            if (container == null || relics <= layouts.Count) return;

            while (layouts.Count < relics)
            {
                var layout = new Control
                {
                    Name = "ExtraRelicLayout" + (layouts.Count + 1),
                    Visible = false,
                    MouseFilter = Control.MouseFilterEnum.Ignore,
                };
                container.AddChild(layout);
                layout.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
                layouts.Add(layout);
            }

            var holders = new List<NTreasureRoomRelicHolder>();
            for (int i = 0; i < relics; i++)
            {
                var holder = SceneHelper.Instantiate<NTreasureRoomRelicHolder>(TreasureHolderScene);
                holder.Name = "ExtraRelicHolder" + (i + 1);
                layouts[relics - 1].AddChild(holder);
                holders.Add(holder);
            }
            ArrangeHolders(container, holders);
        }
        catch (Exception exception)
        {
            BigRoomMod.Log("Could not add relic holders: " + exception);
        }
    }

    private static void ArrangeHolders(Control container, IReadOnlyList<NTreasureRoomRelicHolder> holders)
    {
        var size = container.Size.X < 1f || container.Size.Y < 1f ? new Vector2(900f, 580f) : container.Size;
        var usable = new Vector2(Mathf.Max(320f, size.X - 48f), Mathf.Max(260f, size.Y - 64f));
        var origin = (size - usable) * 0.5f;
        int columns = (int)Math.Ceiling(Math.Sqrt(holders.Count));
        int rows = (holders.Count + columns - 1) / columns;
        var cell = new Vector2(usable.X / columns, usable.Y / rows);

        for (int i = 0; i < holders.Count; i++)
        {
            var holder = holders[i];
            var own = holder.Size.X < 1f || holder.Size.Y < 1f ? new Vector2(136f, 136f) : holder.Size;
            int row = i / columns;
            int inRow = Math.Min(columns, holders.Count - row * columns);
            var center = new Vector2(origin.X + (usable.X - inRow * cell.X) * 0.5f + (i % columns + 0.5f) * cell.X,
                origin.Y + (row + 0.5f) * cell.Y);
            float scale = Mathf.Min(1f, Mathf.Min(Mathf.Max(0.2f, (cell.X - 16f) / own.X), Mathf.Max(0.2f, (cell.Y - 16f) / own.Y)));
            ResetAnchors(holder);
            holder.PivotOffset = own * 0.5f;
            holder.Scale = Vector2.One * scale;
            holder.Position = center - own * 0.5f;
        }
    }

    /// <summary>The game focuses the holder at the player's seat number, which may not exist with many players.</summary>
    public static bool FocusPrefix(NTreasureRoomRelicCollection __instance, ref Control __result)
    {
        try
        {
            var runState = (IRunState)TreasureRunState.GetValue(__instance);
            var holders = (List<NTreasureRoomRelicHolder>)HoldersInUse.GetValue(__instance);
            if (runState == null || runState.Players.Count <= RoomSize.Vanilla || holders.Count == 0) return true;
            var me = LocalContext.GetMe(runState.Players);
            int seat = me == null ? 0 : Math.Max(0, runState.GetPlayerSlotIndex(me));
            __result = holders[seat % holders.Count];
            return false;
        }
        catch (Exception exception)
        {
            BigRoomMod.Log("Could not choose the focused relic: " + exception.Message);
            return true;
        }
    }

    /// <summary>The game puts hands on four sides, so the fifth would cover the first; spread them around the circle.</summary>
    public static void HandPostfix(NHandImage __instance)
    {
        try
        {
            int players = __instance.Player?.RunState?.Players.Count ?? 0;
            if (players <= RoomSize.Vanilla) return;
            float angle = Mathf.Tau * __instance.Index / players;
            __instance.Rotation = angle > Mathf.Pi ? angle - Mathf.Tau : angle;
        }
        catch (Exception exception)
        {
            BigRoomMod.Log("Could not place a hand: " + exception.Message);
        }
    }

    private static void ResetAnchors(Control control)
    {
        control.AnchorLeft = 0f;
        control.AnchorTop = 0f;
        control.AnchorRight = 0f;
        control.AnchorBottom = 0f;
    }
}
