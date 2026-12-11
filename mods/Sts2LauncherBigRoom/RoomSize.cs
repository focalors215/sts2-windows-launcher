#nullable enable
using System;

namespace Sts2LauncherBigRoom;

/// <summary>How many players a room holds with the big-room MOD. Compiled into the launcher too, which edits the setting.</summary>
public static class RoomSize
{
    public const int Vanilla = 4;
    public const int Min = 5;
    public const int Max = 16;
    public const int Default = 8;

    /// <summary>The key in the shared settings file (sts2launcher_lan.json). Only the host's value matters.</summary>
    public const string SettingsKey = "max_players";

    public static int Clamp(int players) => Math.Clamp(players, Min, Max);

    public static int Parse(string? value) => int.TryParse(value, out int players) ? Clamp(players) : Default;
}
